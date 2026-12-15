"""组合模式桥客户端包装（--compose / --compose-negative）与原始响应调用。

包装层位于 casespec 与 U8CoClient 之间：
- 仅在开启 --compose 或 --compose-negative 时启用，关闭时不介入、行为逐字节不变；
- 准入的非预演、无幂等键写调用自动包成 [compose/probe, W]，再拆包还原为单调用响应或异常；
- 预演写（dry_run: true）与带幂等键写（idempotency_key）独立发送并记为非组合；读调用只累计计数；
- --compose-negative 在每个预期成功的准入写 W 之前执行两轮 [W, compose/fail] 回滚证明与受控表校验和对比。
"""

from __future__ import annotations

import threading
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from typing import Any, NamedTuple

from co.client.u8co_errors import U8CoError, U8CoTransport
from co.e2e.casespec.assertutil import status_problem
from co.e2e.casespec.gate import GatedClient, STOP_CODE, STOP_TEXT
from co.e2e.compose_checksum import DEFAULT_ROW_CAP, SqlExec, diff_snapshots, select_tables, snapshot_tables
from co.e2e.compose_registry import (
    COMPOSE_ERROR_CODES,
    COMPOSE_ROUTE,
    ComposeRegistry,
    FAIL_CODE,
    is_write_route,
    short_route,
    unwrap_ok,
    unwrap_step_error,
    wrap_fail_request,
    wrap_probe_request,
)
from co.e2e.compose_report import summarize_calls

_DRY_REASON = "预演不参与组合（响应形状不同）"
_IDEM_REASON = "幂等键按路由登记"


@dataclass(frozen=True)
class StepContext:
    """当前用例步骤的期望，供组合模式判断失败码是否与单调一致。"""

    case: str = ""
    step: int = 0
    expected_status: int | None = None
    expected_code: str = ""


class _CallMeta(NamedTuple):
    short: str
    type_name: str
    op: str


def _unwrap_client(client: Any) -> Any:
    """展开 GatedClient / ComposeClient 包装，同时遵守 GatedClient 的中断闸门。"""
    current = client
    for _ in range(8):
        if isinstance(current, GatedClient):
            if current._stop.is_set():
                raise U8CoError(0, STOP_CODE, STOP_TEXT)
            current = current._client
            continue
        if isinstance(current, ComposeClient):
            current = current._client
            continue
        break
    return current


def _error_payload(exc: U8CoError) -> dict[str, Any]:
    payload: dict[str, Any] = {"ok": False, "code": exc.code, "message": exc.message}
    if exc.detail:
        payload["detail"] = exc.detail
    if exc.field:
        payload["field"] = exc.field
    if exc.hint:
        payload["hint"] = exc.hint
    for attr in ("step", "path", "rolled_back"):
        value = getattr(exc, attr, None)
        if value is not None and value != "":
            payload[attr] = value
    return payload


def raw_call(client: Any, route: str, fields: dict[str, Any]) -> tuple[int, dict[str, Any]]:
    """调用桥并返回 (status, 原始 JSON 对象)，复用 U8CoClient.call 保留组合错误属性。"""
    target = _unwrap_client(client)
    direct = getattr(target, "call_raw", None)
    if callable(direct):
        return direct(route, fields)
    try:
        return 200, target.call(route, fields)
    except U8CoTransport:
        raise
    except U8CoError as exc:
        return exc.status, _error_payload(exc)


def _code_mismatch(ctx: StepContext, status: int, code: str, payload: Mapping[str, Any]) -> bool:
    if ctx.expected_status is not None:
        problem = status_problem(status, dict(payload), ctx.expected_status, ctx.expected_code)
        return bool(problem) and (status != 200 or ctx.expected_status != 200)
    return status != 200 and code in COMPOSE_ERROR_CODES


class ComposeRecorder:
    """线程安全地记录组合模式的写调用、只读跳过计数、超限大表和报告摘要。"""

    def __init__(self, mode: str) -> None:
        self.mode = mode
        self._lock = threading.Lock()
        self.calls: list[dict[str, Any]] = []
        self.read_calls = 0
        self.skipped_tables: set[str] = set()

    def add_call(self, entry: dict[str, Any]) -> None:
        with self._lock:
            self.calls.append(entry)

    def note_read(self) -> None:
        with self._lock:
            self.read_calls += 1

    def note_skipped(self, tables: list[str]) -> None:
        if not tables:
            return
        with self._lock:
            self.skipped_tables.update(tables)

    @staticmethod
    def _row_caused_failure(row: Mapping[str, Any], case: str, step: int, detail: str) -> bool:
        if row.get("case") != case or row.get("step") != step:
            return False
        if not row.get("composite") or row.get("status") == 200:
            return False
        code = str(row.get("code") or "")
        return bool(code) and code in detail

    def mark_step_failed(self, case: str, step: int, detail: str = "") -> None:
        """无声明期望的自定义步骤失败时，仅把错误码出现在失败说明里的非 200 组合调用标为码不符。"""
        if not detail:
            return
        with self._lock:
            for row in self.calls:
                if self._row_caused_failure(row, case, step, detail):
                    row["code_mismatch"] = True

    def build_report(self) -> dict[str, Any]:
        with self._lock:
            calls = [dict(row) for row in self.calls]
            skipped = sorted(self.skipped_tables)
            reads = self.read_calls
        return {
            "mode": self.mode,
            "calls": calls,
            "summary": summarize_calls(calls),
            "read_calls": reads,
            "skipped_tables": skipped,
        }


@dataclass
class _NegOutcome:
    checked: bool = False
    ok: bool | None = None
    leaks: list[str] | None = None
    skipped: list[str] | None = None
    unproven: str = ""


def _unproven_text(missing: list[str], over_cap: list[str]) -> str:
    parts: list[str] = []
    if missing:
        parts.append("库中未找到表：" + "、".join(missing))
    if over_cap:
        parts.append("超过行上限：" + "、".join(over_cap))
    return "；".join(parts)


class ComposeClient:
    """包装 U8CoClient：在 --compose / --compose-negative 模式下改写准入写调用并记账。"""

    def __init__(
        self,
        client: Any,
        registry: ComposeRegistry,
        negative: bool = False,
        sql_exec: SqlExec | None = None,
        row_cap: int = DEFAULT_ROW_CAP,
    ) -> None:
        self._client = client
        self._registry = registry
        self._negative = negative
        self._sql_exec = sql_exec
        self._row_cap = row_cap
        self.recorder = ComposeRecorder("negative" if negative else "compose")
        self._local = threading.local()

    def set_step(self, case: str, step: int, expected_status: int | None, expected_code: str = "") -> None:
        self._local.ctx = StepContext(case, step, expected_status, expected_code)

    def clear_step(self) -> None:
        self._local.ctx = StepContext()

    def mark_step_failed(self, case: str, step: int, detail: str = "") -> None:
        self.recorder.mark_step_failed(case, step, detail)

    def build_report(self) -> dict[str, Any]:
        return self.recorder.build_report()

    def _ctx(self) -> StepContext:
        ctx = getattr(self._local, "ctx", None)
        return ctx if isinstance(ctx, StepContext) else StepContext()

    def _should_prove_rollback(self, ctx: StepContext) -> bool:
        return self._negative and ctx.expected_status in (200, None)

    def _check_fail_reply(self, status: int, payload: Mapping[str, Any], pass_name: str) -> None:
        if status != 409 or payload.get("code") != FAIL_CODE or payload.get("rolled_back") is not True:
            got = f"{status} {payload.get('code')} rolled_back={payload.get('rolled_back')}"
            raise U8CoError(500, "rollback_proof_failed", f"{pass_name} 期望 409 {FAIL_CODE} 且 rolled_back=true，实际 {got}")

    def _run_pass2(self, route: str, fields: Mapping[str, Any], raw_tables: list[Any]) -> _NegOutcome:
        if self._sql_exec is None:
            raise U8CoError(500, "rollback_proof_failed", "回滚证明缺少 SQL 通道")
        sel = select_tables(self._sql_exec, raw_tables, self._row_cap)
        self.recorder.note_skipped(sel.over_cap)
        if sel.missing or sel.over_cap:
            return _NegOutcome(True, None, [], sel.over_cap, _unproven_text(sel.missing, sel.over_cap))
        before = snapshot_tables(self._sql_exec, sel.bounded, "compose-neg-before")
        status, payload = raw_call(self._client, COMPOSE_ROUTE, wrap_fail_request(route, fields))
        self._check_fail_reply(status, payload, "回滚证明第二轮")
        after = snapshot_tables(self._sql_exec, sel.bounded, "compose-neg-after")
        leaks = diff_snapshots(before, after)
        return _NegOutcome(True, not leaks, leaks, [])

    def _run_negative(self, route: str, fields: Mapping[str, Any], ctx: StepContext) -> _NegOutcome:
        status, payload = raw_call(self._client, COMPOSE_ROUTE, wrap_fail_request(route, fields))
        # 自定义步骤里的拒绝调用会在步骤 0 返回业务 4xx（未走到 compose/fail），按预期跳过回滚证明。
        if ctx.expected_status is None and 400 <= status < 500 and payload.get("step") == 0 and payload.get("code") not in COMPOSE_ERROR_CODES:
            return _NegOutcome(False, None, [], [])
        self._check_fail_reply(status, payload, "回滚证明第一轮")
        detail = payload.get("detail")
        tables = detail.get("written_tables") if isinstance(detail, Mapping) else None
        if not isinstance(tables, list) or not tables:
            raise U8CoError(500, "rollback_unproven", "rollback_unproven: compose/fail 缺少或返回空 detail.written_tables")
        return self._run_pass2(route, fields, tables)

    def _record(self, base: dict[str, Any], status: int, code: str, payload: Mapping[str, Any]) -> None:
        ctx = self._ctx()
        mismatch = bool(base.get("code_mismatch")) or (
            bool(base.get("composite")) and _code_mismatch(ctx, status, code, payload)
        )
        row = {**base, "case": ctx.case, "step": ctx.step, "status": status, "code": code, "code_mismatch": mismatch}
        self.recorder.add_call(row)

    def _call_standalone(self, route: str, fields: dict[str, Any], meta: _CallMeta, reason: str) -> dict[str, Any]:
        base = {
            "route": meta.short,
            "type": meta.type_name,
            "op": meta.op,
            "composite": False,
            "reason": reason,
            "dry_run": fields.get("dry_run") is True,
        }
        try:
            result = self._client.call(route, fields)
            self._record(base, 200, "", result)
            return result
        except U8CoError as exc:
            self._record(base, exc.status, exc.code, _error_payload(exc))
            raise

    def _raise_neg_outcome(self, base: dict[str, Any], neg: _NegOutcome) -> None:
        base.update(negative_checked=neg.checked, negative_ok=neg.ok)
        if neg.skipped:
            base["skipped_tables"] = list(neg.skipped)
        if neg.checked and neg.ok is None:
            reason = neg.unproven or "无法完成表校验和"
            base["rollback_unproven"] = reason
            err = U8CoError(500, "rollback_unproven", "rollback_unproven: " + reason)
            self._record(base, 500, "rollback_unproven", _error_payload(err))
            raise err
        if neg.ok is False:
            leaks = list(neg.leaks or ["表校验和不一致"])
            base["rollback_leak"] = leaks
            err = U8CoError(500, "rollback_leak", "rollback_leak: " + "；".join(leaks))
            self._record(base, 500, "rollback_leak", _error_payload(err))
            raise err

    def _apply_negative(self, route: str, fields: dict[str, Any], ctx: StepContext, base: dict[str, Any]) -> None:
        try:
            neg = self._run_negative(route, fields, ctx)
        except U8CoError as exc:
            if exc.code == STOP_CODE:
                raise
            is_unproven = exc.code == "rollback_unproven"
            base.update(negative_checked=True, negative_ok=(None if is_unproven else False))
            if is_unproven:
                base["rollback_unproven"] = exc.message
            self._record(base, exc.status, exc.code, _error_payload(exc))
            raise
        except (RuntimeError, ValueError) as exc:
            err = U8CoError(500, "rollback_proof_failed", "回滚证明查询失败：" + str(exc)[:200])
            base.update(negative_checked=True, negative_ok=False)
            self._record(base, 500, "rollback_proof_failed", _error_payload(err))
            raise err from exc
        self._raise_neg_outcome(base, neg)

    def _call_composite(self, route: str, fields: dict[str, Any], meta: _CallMeta) -> dict[str, Any]:
        ctx = self._ctx()
        base: dict[str, Any] = {
            "route": meta.short,
            "type": meta.type_name,
            "op": meta.op,
            "composite": True,
            "reason": "",
            "dry_run": False,
        }
        if self._should_prove_rollback(ctx):
            self._apply_negative(route, fields, ctx, base)
        status, payload = raw_call(self._client, COMPOSE_ROUTE, wrap_probe_request(route, fields))
        if status == 200 and payload.get("ok") is True:
            unwrapped = unwrap_ok(payload, 1)
            self._record(base, 200, "", unwrapped)
            return unwrapped
        err, stage = unwrap_step_error(status, payload, expected_step=1)
        if stage in ("probe", "wrapper"):
            base.update(stage=stage, wrapper_status=status, wrapper_code=str(payload.get("code") or ""), code_mismatch=True)
        self._record(base, err.status, err.code, _error_payload(err))
        raise err

    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        if not is_write_route(route):
            if short_route(route) != "transactions":
                self.recorder.note_read()
            return self._client.call(route, fields)
        admitted, type_name, op, reason = self._registry.check(route, fields)
        meta = _CallMeta(short_route(route), type_name, op)
        if not admitted:
            return self._call_standalone(route, fields, meta, reason)
        if fields.get("dry_run") is True:
            return self._call_standalone(route, fields, meta, _DRY_REASON)
        key = fields.get("idempotency_key")
        if isinstance(key, str) and key:
            return self._call_standalone(route, fields, meta, _IDEM_REASON)
        return self._call_composite(route, fields, meta)

    def __getattr__(self, name: str) -> Any:
        return getattr(self._client, name)


def build_sql_exec(env_ref: Callable[[], Any]) -> SqlExec:
    """绑定 casespec.sqlexec.run_guarded 作为回滚证明的 SQL 通道。"""
    from co.e2e.casespec.sqlexec import run_guarded

    def _exec(query: str, label: str) -> str:
        return run_guarded(env_ref(), query, label)

    return _exec
