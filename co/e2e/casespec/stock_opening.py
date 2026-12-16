"""库存期初结存单（stock_opening，U8 单据类型 34）。新增走 U8 官方 EAI 导入（每行一张单据），修改、审核、弃审、删除走
USERPCO；写操作只对桥 config.json 的 testAccounts 里的账套开放。

stock-opening-test-only：预演审核不存在的期初结存单，非测试账套 403 test_account_only / feature_disabled（测试账套 N/A）。
stock-opening-closed：启用年度起已有库存月结的测试账套上新增 → 409 u8_rejected，张数不变。
stock-opening-update：测试账套、IA 未期初记账且首月未月结时：新增 → 预演修改不变 → 改数量与单价并核对 iPrice 重算 → 增行（op=add）回读 2 行与金额 → 删行（op=delete）留 1 行 → 删末行 400 → 换仓 409 → 删除。
stock-opening-update-add-400：修改时 op=add 触发查库拒绝（未知存货、超小数位、非货位仓填货位；账套有批次存货或货位仓时同测缺批号与非末级货位）→ 400。
stock-opening-update-ia-posted-409：bflag_IA=1 时修改 → 409 state_mismatch「存货核算已期初记账…」。
stock-opening-update-closed-409：首月已月结且 bflag_IA=0 时修改未审核期初单 → 409 u8_rejected「库存启用的第一个月…月结…」。
stock-opening-update-test-only：非测试账套 / 总开关关闭时预演修改 → 403 test_account_only / feature_disabled。
"""

from __future__ import annotations

import re
from decimal import Decimal

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_opening_sql import (
    stock_opening_extra_pick_sql,
    stock_opening_line_sql,
    stock_opening_lines_sql,
    stock_opening_unverified_sql,
    stock_pick_sql,
    stock_state_sql,
)
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.casespec.tier2 import TIER2_TEXT, refusal_verdict, tier2_refused

KIND = "stock_opening"
CREATE = "/v1/vouchers/create"
DELETE = "/v1/vouchers/delete"
UPDATE = "/v1/vouchers/update"
VERIFY = "/v1/vouchers/verify"
_TEST_ONLY_TEXT = "期初结存单只对配置为测试账套的账套开放"
_CLOSED_TEXT = ("库存启用的第一个月", "月结")
_IA_POSTED_TEXT = "存货核算已期初记账"
_NOT_TEST_NA = f"桥没开第二级写入或账套不在 testAccounts 里（{TIER2_TEXT}，stock-opening-test-only 覆盖）"
_PROBE_ID = 2147483647
_YMD = re.compile(r"^\d{4}-\d{2}-\d{2}\Z")


def _send(env: Env, route: str, body: dict) -> tuple[int, dict]:
    fields = auth_fields(env)
    fields.update(body)
    return invoke(env.client, route, fields)


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _not_test(status: int, payload: dict) -> bool:
    return tier2_refused(status, payload)


def stock_state(env: Env, spec: CaseSpec) -> tuple[str, str, str, int]:
    """(库存启用日期, 有已月结月份 "0" / "1", 存货核算已期初记账 "0" / "1", 期初结存单张数；读不到为 -1)。"""
    parts = [part.strip() for part in first_cell(run_guarded(env, stock_state_sql(), spec.name)).split("|")]
    parts += [""] * (4 - len(parts))
    start = parts[0] if _YMD.match(parts[0]) else ""
    count = int(parts[3]) if parts[3].isdigit() else -1
    return start, parts[1], parts[2], count


def _pick(env: Env, spec: CaseSpec) -> tuple[str, str] | None:
    wh, _sep, inv = first_cell(run_guarded(env, stock_pick_sql(), spec.name)).partition("|")
    wh, inv = wh.strip(), inv.strip()
    return (wh, inv) if wh and inv else None


def stock_opening_test_only(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    status, payload = _send(env, VERIFY, {"type": KIND, "id": _PROBE_ID, "action": "verify", "dry_run": True})
    if _not_test(status, payload):
        return refusal_verdict(payload, _TEST_ONLY_TEXT, "预演期初结存单审核")
    if status in (200, 404) or (status == 409 and payload.get("code") == "state_mismatch"):
        return "N/A", f"账套在桥的 testAccounts 里（预演回 {status}）"
    return "FAIL", f"预演期初结存单审核应 {TIER2_TEXT}（测试账套 404 或 409），实际 " + _brief(status, payload)


def stock_opening_update_test_only(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    body = {"type": KIND, "id": _PROBE_ID, "head": {"cmemo": "回归"}, "dry_run": True}
    status, payload = _send(env, UPDATE, body)
    if _not_test(status, payload):
        return refusal_verdict(payload, _TEST_ONLY_TEXT, "预演期初结存单修改")
    if status in (200, 404) or (status == 409 and payload.get("code") == "state_mismatch"):
        return "N/A", f"账套在桥的 testAccounts 里（预演修改回 {status}）"
    return "FAIL", f"预演期初结存单修改应 {TIER2_TEXT}（测试账套 404 或 409），实际 " + _brief(status, payload)


def _closed_na(start: str, closed: str, ia_posted: str, count: int) -> str:
    if not start:
        return "库存管理未启用"
    if closed != "1":
        return f"库存启用（{start}）以来没有已月结的月份（U8 允许增删期初）"
    if ia_posted == "1":
        return "存货核算已期初记账（桥先回 409 state_mismatch，碰不到 U8 的月结规则）"
    if count < 0:
        return "读不到期初结存单张数"
    return ""


def _cleanup(env: Env, payload: dict) -> None:
    docs = payload.get("docs") if isinstance(payload.get("docs"), list) else [payload]
    for doc in docs:
        doc_id = doc.get("id") if isinstance(doc, dict) else None
        if type(doc_id) is int and doc_id > 0:
            _send(env, DELETE, {"type": KIND, "id": doc_id})


def stock_opening_closed(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    start, closed, ia_posted, before = stock_state(env, spec)
    reason = _closed_na(start, closed, ia_posted, before)
    if reason:
        return "N/A", reason
    picked = _pick(env, spec)
    if picked is None:
        return "N/A", "挑不到不管货位的仓库或不管批次、保质期的单计量存货"
    head = {"cwhcode": picked[0], "cmemo": "回归期初（应被拒绝）"}
    lines = [{"cinvcode": picked[1], "iquantity": 1}]
    status, payload = _send(env, CREATE, {"type": KIND, "head": head, "lines": lines})
    if _not_test(status, payload):
        return "N/A", _NOT_TEST_NA
    after = stock_state(env, spec)[3]
    if status == 200:
        _cleanup(env, payload)
        return "FAIL", f"库存已有月结时新增期初结存单应被 U8 拒绝，却建成了：{payload}"[:240]
    message = str(payload.get("message"))
    if status != 409 or payload.get("code") != "u8_rejected" or not all(part in message for part in _CLOSED_TEXT):
        return "FAIL", "新增应 409 u8_rejected「库存启用的第一个月已月结…」，实际 " + _brief(status, payload)
    if after != before:
        return "FAIL", f"U8 拒绝后期初结存单张数应不变：之前 {before}，之后 {after}"
    return "PASS", f"库存已月结：新增期初结存单（{picked[0]} / {picked[1]}）409 u8_rejected，没有留下单据"


def _read_line(env: Env, spec: CaseSpec, doc_id: int) -> tuple[int, Decimal, Decimal, Decimal]:
    parts = first_cell(run_guarded(env, stock_opening_line_sql(doc_id), spec.name)).split("|")
    return int(parts[0]), Decimal(parts[1]), Decimal(parts[2]), Decimal(parts[3])


def _read_lines(env: Env, spec: CaseSpec, doc_id: int) -> list[tuple[int, str, Decimal, Decimal, Decimal]]:
    out = []
    for line in run_guarded(env, stock_opening_lines_sql(doc_id), spec.name).splitlines():
        if line.startswith("ROW:"):
            p = line[4:].strip().split("|")
            out.append((int(p[0]), p[1], Decimal(p[2]), Decimal(p[3]), Decimal(p[4])))
    return out


def _pick_extra(env: Env, spec: CaseSpec) -> tuple[str, str, str, str]:
    raw = first_cell(run_guarded(env, stock_opening_extra_pick_sql(), spec.name))
    parts = [p.strip() for p in raw.split("|")]
    parts += [""] * (4 - len(parts))
    return parts[0], parts[1], parts[2], parts[3]


def _check_add_del_wh(env: Env, spec: CaseSpec, doc: tuple[int, int], extra: tuple[str, str]) -> str | None:
    doc_id, lid = doc
    inv2, wh2 = extra
    if inv2:
        a_st, a_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "lines": [{"op": "add", "cinvcode": inv2, "iquantity": 3, "iunitcost": 4}]})
        if a_st != 200:
            return "期初 op=add 失败：" + _brief(a_st, a_pl)
        rows = _read_lines(env, spec, doc_id)
        if len(rows) != 2 or rows[1][1] != inv2 or rows[1][4] != Decimal("12"):
            return f"期初 op=add 后回读不符：{rows}"
        d_st, d_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "lines": [{"op": "delete", "line_id": lid}]})
        if d_st != 200 or len(_read_lines(env, spec, doc_id)) != 1:
            return "期初删去第 1 行失败：" + _brief(d_st, d_pl)
        lid = _read_lines(env, spec, doc_id)[0][0]
    last_st, last_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "lines": [{"op": "delete", "line_id": lid}]})
    if last_st != 400:
        return "期初删全部明细应 400：" + _brief(last_st, last_pl)
    if wh2:
        w_st, w_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "head": {"cwhcode": wh2}})
        if w_st != 409 or "更换仓库" not in str(w_pl.get("message") or ""):
            return "期初换仓库应 409：" + _brief(w_st, w_pl)
    return None


def stock_opening_update(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    start, closed, ia_posted, _count = stock_state(env, spec)
    if not start or closed == "1" or ia_posted == "1":
        return "N/A", f"期初不可写（start={start!r} closed={closed} ia_posted={ia_posted}）"
    picked = _pick(env, spec)
    if picked is None:
        return "N/A", "挑不到非货位仓或普通存货"
    inv2, wh2, _batch_inv, _bin_info = _pick_extra(env, spec)
    st, made = _send(env, CREATE, {"type": KIND, "head": {"cwhcode": picked[0], "cmemo": "期初修改回归"}, "lines": [{"cinvcode": picked[1], "iquantity": 4, "iunitcost": 2.5}]})
    if _not_test(st, made):
        return "N/A", _NOT_TEST_NA
    if st != 200:
        return "FAIL", "新增期初失败：" + _brief(st, made)
    doc_id = made["id"]
    try:
        lid, q0, _c0, p0 = _read_line(env, spec, doc_id)
        d_st, d_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "lines": [{"op": "update", "line_id": lid, "iquantity": 8, "iunitcost": 3}], "dry_run": True})
        if d_st != 200 or d_pl.get("mode") != "rollback" or _read_line(env, spec, doc_id)[1] != q0:
            return "FAIL", "期初修改预演失败或改了数据：" + _brief(d_st, d_pl)
        u_st, u_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "lines": [{"op": "update", "line_id": lid, "iquantity": 8, "iunitcost": 3}]})
        if u_st != 200:
            return "FAIL", "期初修改失败：" + _brief(u_st, u_pl)
        _lid, q1, _c1, p1 = _read_line(env, spec, doc_id)
        if q1 != Decimal("8") or p1 != Decimal("24"):
            return "FAIL", f"修改后数量/金额不符：qty={q1} price={p1}（原 price={p0}）"
        err = _check_add_del_wh(env, spec, (doc_id, lid), (inv2, wh2))
        if err:
            return "FAIL", err
        return "PASS", f"期初结存单({doc_id}) 预演、改数量单价、增删行、删末行 400 与换仓 409 全部通过"
    finally:
        _cleanup(env, made)


def _check_bin_add_refusal(env: Env, bin_info: str, inv: str) -> str | None:
    if not bin_info or ":" not in bin_info:
        return None
    bwh, pos_ok, pos_non_end = (bin_info.split(":") + ["", "", ""])[:3]
    if not bwh or not pos_ok:
        return None
    st, made = _send(env, CREATE, {"type": KIND, "head": {"cwhcode": bwh, "cmemo": "期初货位增行拒绝"}, "lines": [{"cinvcode": inv, "iquantity": 2, "cposition": pos_ok}]})
    if st != 200:
        return "新建货位仓期初失败：" + _brief(st, made)
    try:
        bad_pos = pos_non_end or "NO_SUCH_POS_999"
        r_st, r_pl = _send(env, UPDATE, {"type": KIND, "id": made["id"], "lines": [{"op": "add", "cinvcode": inv, "iquantity": 1, "cposition": bad_pos}]})
        if r_st != 400:
            return f"货位仓 op=add 非法货位 {bad_pos} 应 400：" + _brief(r_st, r_pl)
    finally:
        _cleanup(env, made)
    return None


def stock_opening_update_add_400(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    start, closed, ia_posted, _count = stock_state(env, spec)
    if not start or closed == "1" or ia_posted == "1":
        return "N/A", f"期初不可写（start={start!r} closed={closed} ia_posted={ia_posted}）"
    picked = _pick(env, spec)
    if picked is None:
        return "N/A", "挑不到非货位仓或普通存货"
    _inv2, _wh2, batch_inv, bin_info = _pick_extra(env, spec)
    st, made = _send(env, CREATE, {"type": KIND, "head": {"cwhcode": picked[0], "cmemo": "期初增行拒绝"}, "lines": [{"cinvcode": picked[1], "iquantity": 2}]})
    if _not_test(st, made):
        return "N/A", _NOT_TEST_NA
    if st != 200:
        return "FAIL", "新增期初失败：" + _brief(st, made)
    doc_id = made["id"]
    try:
        bad_lines = [
            ("未知存货", {"op": "add", "cinvcode": "NO_SUCH_INV_999", "iquantity": 1}),
            ("超小数位", {"op": "add", "cinvcode": picked[1], "iquantity": 1.1234567}),
            ("非货位仓填货位", {"op": "add", "cinvcode": picked[1], "iquantity": 1, "cposition": "P01"}),
        ]
        if batch_inv:
            bad_lines.append(("缺批号", {"op": "add", "cinvcode": batch_inv, "iquantity": 1}))
        for label, line in bad_lines:
            r_st, r_pl = _send(env, UPDATE, {"type": KIND, "id": doc_id, "lines": [line]})
            if r_st != 400:
                return "FAIL", f"期初 op=add {label} 应 400：" + _brief(r_st, r_pl)
        bin_err = _check_bin_add_refusal(env, bin_info, picked[1])
        if bin_err:
            return "FAIL", bin_err
        return "PASS", f"期初结存单({doc_id}) op=add 查库拒绝校验全部 400"
    finally:
        _cleanup(env, made)


def stock_opening_update_ia_posted(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    start, _closed, ia_posted, _count = stock_state(env, spec)
    if not start or ia_posted != "1":
        return "N/A", "存货核算未期初记账（bflag_IA != 1）"
    st, pl = _send(env, UPDATE, {"type": KIND, "id": _PROBE_ID, "head": {"cmemo": "不应改"}})
    if _not_test(st, pl):
        return "N/A", _NOT_TEST_NA
    if st != 409 or pl.get("code") != "state_mismatch" or _IA_POSTED_TEXT not in str(pl.get("message") or ""):
        return "FAIL", f"IA 已期初记账应 409「{_IA_POSTED_TEXT}」，实际 " + _brief(st, pl)
    return "PASS", "存货核算已期初记账时修改期初单 409 state_mismatch"


def stock_opening_update_closed(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    start, closed, ia_posted, count = stock_state(env, spec)
    reason = _closed_na(start, closed, ia_posted, count)
    if reason:
        return "N/A", reason
    raw = first_cell(run_guarded(env, stock_opening_unverified_sql(), spec.name))
    if "|" not in raw:
        return "N/A", "没有未审核的期初结存单"
    doc_s, line_s = raw.split("|", 1)
    st, pl = _send(env, UPDATE, {"type": KIND, "id": int(doc_s), "lines": [{"op": "update", "line_id": int(line_s), "iquantity": 2}]})
    if _not_test(st, pl):
        return "N/A", _NOT_TEST_NA
    msg = str(pl.get("message") or "")
    if st != 409 or pl.get("code") != "u8_rejected" or not all(part in msg for part in _CLOSED_TEXT):
        return "FAIL", "库存首月已月结修改期初应 409 u8_rejected，实际 " + _brief(st, pl)
    return "PASS", f"库存首月已月结修改期初({doc_s}) 409 u8_rejected"


STOCK_OPENING_OPS = {
    "stock_opening_test_only": stock_opening_test_only,
    "stock_opening_closed": stock_opening_closed,
    "stock_opening_update": stock_opening_update,
    "stock_opening_update_add_400": stock_opening_update_add_400,
    "stock_opening_update_ia_posted": stock_opening_update_ia_posted,
    "stock_opening_update_closed": stock_opening_update_closed,
    "stock_opening_update_test_only": stock_opening_update_test_only,
}


def stock_opening_cases() -> list[CaseSpec]:
    write = frozenset(("new:stock_opening", "w:stock_opening", "stock", "period:close"))
    read = frozenset(("period:close",))
    return [
        CaseSpec("stock-opening-test-only", "非测试账套预演期初结存单审核：403 test_account_only / feature_disabled（测试账套 N/A）",
                 (), (Step("custom", sql_name="stock_opening_test_only", id_from="none"),), True, tags=read, routes=(VERIFY,)),
        CaseSpec("stock-opening-closed", "库存已有月结时新增期初结存单 409 u8_rejected，张数不变",
                 (), (Step("custom", sql_name="stock_opening_closed", id_from="none"),), True, tags=write, routes=(CREATE,)),
        CaseSpec("stock-opening-update", "期初结存单修改（测试账套、IA 未记账、首月未月结）：预演、改数量单价、增删行与换仓 409",
                 (), (Step("custom", sql_name="stock_opening_update", id_from="none"),), True, tags=write, routes=(CREATE, UPDATE, DELETE)),
        CaseSpec("stock-opening-update-add-400", "期初结存单修改 op=add 查库拒绝（未知存货、小数位、缺批号、非法货位）400",
                 (), (Step("custom", sql_name="stock_opening_update_add_400", id_from="none"),), True, tags=write, routes=(CREATE, UPDATE, DELETE)),
        CaseSpec("stock-opening-update-ia-posted-409", "存货核算已期初记账（bflag_IA=1）时修改期初结存单 409",
                 (), (Step("custom", sql_name="stock_opening_update_ia_posted", id_from="none"),), True, tags=read, routes=(UPDATE,)),
        CaseSpec("stock-opening-update-closed-409", "库存首月已月结时修改未审核期初结存单 409 u8_rejected",
                 (), (Step("custom", sql_name="stock_opening_update_closed", id_from="none"),), True, tags=write, routes=(UPDATE,)),
        CaseSpec("stock-opening-update-test-only", "非测试账套预演修改期初结存单 403 test_account_only / feature_disabled",
                 (), (Step("custom", sql_name="stock_opening_update_test_only", id_from="none"),), True, tags=read, routes=(UPDATE,)),
    ]
