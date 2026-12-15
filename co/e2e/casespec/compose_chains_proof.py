"""CRM 组合链路用例的公共调用、回滚证明（两轮 written_tables 校验和）与清理辅助。"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from typing import Any

from co.client.u8co_errors import U8CoError
from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.compose_chains_sql import doc_exists_sql, head_table
from co.e2e.casespec.env import Env
from co.e2e.casespec.flow_read_sql import flow_sql
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.compose_checksum import DEFAULT_ROW_CAP, SqlExec, diff_snapshots, select_tables, snapshot_tables
from co.e2e.compose_mode import raw_call
from co.e2e.compose_registry import COMPOSE_ROUTE, FAIL_CODE, FAIL_PATH

VERIFY_ROUTE = "/v1/vouchers/verify"
DELETE_ROUTE = "/v1/vouchers/delete"
CLEANUP_KEY = "compose_cleanup"
_STALE_TEXT = "已复核开票数量"


class ChainFail(RuntimeError):
    pass


def send(env: Env, route: str, body: dict[str, Any]) -> tuple[int, dict[str, Any]]:
    fields = auth_fields(env)
    fields.update(body)
    return invoke(env.client, route, fields)


def compose_call(env: Env, steps: list[dict[str, Any]]) -> tuple[int, dict[str, Any]]:
    fields = auth_fields(env)
    fields["dry_run"] = False
    fields["steps"] = steps
    return raw_call(env.client, COMPOSE_ROUTE, fields)


def brief(status: int, payload: dict[str, Any]) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def undo_steps(kind: str, doc_id: int) -> list[dict[str, Any]]:
    return [
        {"path": "vouchers/verify", "body": {"type": kind, "id": doc_id, "action": "unverify"}},
        {"path": "vouchers/delete", "body": {"type": kind, "id": doc_id}},
    ]


def step_id(payload: dict[str, Any], index: int = 0) -> int:
    steps = payload.get("steps")
    if not isinstance(steps, list) or index >= len(steps):
        raise ChainFail("组合响应缺少步骤结果")
    result = steps[index].get("result") if isinstance(steps[index], dict) else None
    raw = result.get("id") if isinstance(result, dict) else None
    if isinstance(raw, int) and not isinstance(raw, bool) and raw > 0:
        return raw
    raise ChainFail("步骤响应缺少有效单据 id")


def assert_ok(status: int, payload: dict[str, Any]) -> None:
    if status != 200 or payload.get("ok") is not True:
        raise ChainFail(f"组合失败：{brief(status, payload)}")


def assert_neg_fail(status: int, payload: dict[str, Any]) -> None:
    if status != 409 or payload.get("code") != FAIL_CODE or payload.get("rolled_back") is not True:
        raise ChainFail(f"负例期望 409 {FAIL_CODE} 且 rolled_back=true，实际 {brief(status, payload)} rolled_back={payload.get('rolled_back')}")


def is_stale_refuse(status: int, payload: dict[str, Any]) -> bool:
    return status == 409 and payload.get("code") == "state_mismatch" and _STALE_TEXT in str(payload.get("message") or "")


def _row_cap_of(env: Env) -> int:
    cap = getattr(env.ctx, "compose_row_cap", None)
    return cap if isinstance(cap, int) and not isinstance(cap, bool) and cap > 0 else DEFAULT_ROW_CAP


def _require_written_tables(kind: str, payload: dict[str, Any]) -> list[Any]:
    detail = payload.get("detail")
    tables = detail.get("written_tables") if isinstance(detail, dict) else None
    if not isinstance(tables, list) or not tables:
        raise ChainFail("rollback_unproven: 负例 compose/fail 缺少或返回空 detail.written_tables")
    want_head = head_table(kind)
    if want_head.lower() not in {str(item).lower() for item in tables}:
        raise ChainFail(f"负例 written_tables 未包含主表 {want_head}，前序步骤未实际写入")
    return tables


def _unproven_reason(missing: list[str], over_cap: list[str]) -> str:
    parts: list[str] = []
    if missing:
        parts.append("未找到表：" + "、".join(missing))
    if over_cap:
        parts.append("超过行上限：" + "、".join(over_cap))
    return "；".join(parts)


def prove_pass2(env: Env, sql_exec: SqlExec, kind: str, steps: list[dict[str, Any]], first_pl: dict[str, Any]) -> None:
    """核对第一轮返回的 written_tables 含主表，并用两轮快照比对证明全部触及表无回滚泄漏。"""
    tables = _require_written_tables(kind, first_pl)
    sel = select_tables(sql_exec, tables, _row_cap_of(env))
    if sel.missing or sel.over_cap:
        raise ChainFail("rollback_unproven: " + _unproven_reason(sel.missing, sel.over_cap))
    before = snapshot_tables(sql_exec, sel.bounded, "neg-before")
    st2, pl2 = compose_call(env, [*steps, {"path": FAIL_PATH, "body": {}}])
    assert_neg_fail(st2, pl2)
    after = snapshot_tables(sql_exec, sel.bounded, "neg-after")
    leaks = diff_snapshots(before, after)
    if leaks:
        raise ChainFail("rollback_leak: " + "；".join(leaks))


def prove_neg(env: Env, sql_exec: SqlExec, kind: str, steps: list[dict[str, Any]]) -> None:
    st, pl = compose_call(env, [*steps, {"path": FAIL_PATH, "body": {}}])
    assert_neg_fail(st, pl)
    prove_pass2(env, sql_exec, kind, steps, pl)


def cleanup_doc(env: Env, kind: str, doc_id: int, verified: bool, allow_stale: bool = False) -> tuple[str, str]:
    """返回 (错误说明, 备注说明)。allow_stale 遇到 409 state_mismatch 时返回备注而非静默成功。"""
    if doc_id <= 0:
        return "", ""
    if verified:
        st, pl = send(env, VERIFY_ROUTE, {"type": kind, "id": doc_id, "action": "unverify"})
        if st != 200:
            return f"清理弃审 {kind} {doc_id} 失败：{brief(st, pl)}", ""
    st, pl = send(env, DELETE_ROUTE, {"type": kind, "id": doc_id})
    if st == 200 and pl.get("deleted") is True:
        return "", ""
    if allow_stale and st == 409 and pl.get("code") == "state_mismatch":
        return "", f"清理删除 {kind} {doc_id} 遇到 U8 残留 409，已留待快照还原"
    return f"清理删除 {kind} {doc_id} 失败：{brief(st, pl)}", ""


def finish(result: tuple[str, str], cleanup_err: str) -> tuple[str, str]:
    if not cleanup_err:
        return result
    head = (result[1] + "；") if result[0] == "FAIL" else ""
    return "FAIL", (head + cleanup_err)[:240]


def stash_cleanup(env: Env, kind: str, doc_id: int, extra: str = "") -> None:
    env.made[CLEANUP_KEY] = f"{kind}|{doc_id}|{extra}"


def _verify_cleaned(env: Env, spec: CaseSpec, query_fn: Callable[[Env, str, str], str], meta: tuple[str, int, str, str]) -> str:
    kind, doc_id, so_id, before_fh = meta
    if first_cell(query_fn(env, doc_exists_sql(kind, doc_id), spec.name)).strip() != "0|0":
        return f"清理后 {kind} {doc_id} 仍有残留"
    if kind == "dispatch" and so_id and before_fh:
        got = Decimal(first_cell(query_fn(env, flow_sql("so_fh", so_id, env.bag), spec.name)).strip())
        if got != Decimal(before_fh):
            return "清理后订单已发货数量未回退"
    return ""


def run_cleanup_step(env: Env, spec: CaseSpec, query_fn: Callable[[Env, str, str], str]) -> tuple[str, str]:
    raw = env.made.pop(CLEANUP_KEY, "")
    if not raw:
        return "FAIL", "缺少待清理单据记录"
    parts = raw.split("|")
    kind, doc_id = parts[0], int(parts[1])
    allow_stale = len(parts) > 2 and parts[2] == "stale"
    so_id = parts[3] if len(parts) > 3 else ""
    before_fh = parts[4] if len(parts) > 4 else ""
    err, note = cleanup_doc(env, kind, doc_id, True, allow_stale=allow_stale)
    if err:
        return "FAIL", err
    if not note:
        leftover = _verify_cleaned(env, spec, query_fn, (kind, doc_id, so_id, before_fh))
        if leftover:
            return "FAIL", leftover
    return "PASS", note or f"已清理 {kind} {doc_id}"


def compensate_chain(env: Env, _case: str) -> str:
    raw = env.made.pop(CLEANUP_KEY, "")
    if not raw:
        return "没有待补偿的组合链路单据"
    parts = raw.split("|")
    kind, doc_id = parts[0], int(parts[1])
    allow_stale = len(parts) > 2 and parts[2] == "stale"
    try:
        err, note = cleanup_doc(env, kind, doc_id, True, allow_stale=allow_stale)
    except (U8CoError, OSError, RuntimeError, ValueError) as exc:
        return f"补偿清理 {kind} {doc_id} 出错：{str(exc)[:80]}"
    return err or note or f"已补偿清理 {kind} {doc_id}"


def setup_doc(env: Env, route: str, body: dict[str, Any], kind: str, verify: bool) -> int:
    st, pl = send(env, route, body)
    raw = pl.get("id") if st == 200 else None
    if not (isinstance(raw, int) and not isinstance(raw, bool) and raw > 0):
        raise ChainFail(f"前置建单 {kind} 失败：{brief(st, pl)}")
    if verify:
        vst, vpl = send(env, VERIFY_ROUTE, {"type": kind, "id": raw, "action": "verify"})
        if vst != 200:
            cleanup_doc(env, kind, raw, False)
            raise ChainFail(f"前置审核 {kind} {raw} 失败：{brief(vst, vpl)}")
    return raw
