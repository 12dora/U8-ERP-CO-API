"""总账现金流量录入（gl/vouchers/cash_flow，桥 GlCashFlow 经 U8CashFlow.VoucherProvider 的 _IGlVoucherProvider 保存）。

gl-voucher-cash-flow、gl-voucher-cash-flow-void 的前提是总账启用「现金流量必须录项目」且测试银行科目是现金流量科目，否则记 N/A。
gl-voucher-cash-flow：新建一张带现金流量的银行凭证（账套要求现金流量平衡，不能建不带现金流量的银行凭证）→
  预演（rollback）拆成两行，回滚后仍是原来的一行 → 设置成一行（同项目同金额）→ 拆成两行（0.4 + 0.6）→
  合计与凭证金额不符 409 u8_rejected、现金流量仍是两行 → lines 空数组清空（账套要求现金流量科目必须指定项目时 U8 拒绝、原样不动）→ 作废并删除。每步之后 load 核对现金流量。
gl-voucher-cash-flow-void：新建银行凭证 → 作废 → 设置现金流量 409 state_mismatch（作废凭证）→ 删除。
gl-voucher-cash-flow-closed：挑一张总账已结账月份的凭证，预演（dry_run）清空现金流量 409 period_closed；
  账套没有已结账月份的凭证记 N/A。只发预演请求，即使闸门失效也由预演回滚。
gl-voucher-cash-flow-bad-body：不带 sign、no、lines，登录前 400。

步骤 kind 为 "custom"，sql_name 是操作名（GL_CASH_FLOW_OPS 并入 ops_run）。
"""

from __future__ import annotations

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_copy import _create, _drop_all, _Fail, _flows, _ident, _load, _must, _norm, cash_flow_na
from co.e2e.casespec.gl_post import _send, _want
from co.e2e.casespec.gl_voucher_bodies import BANK_DATA
from co.e2e.casespec.gl_voucher_sql import GlKey, cash_item, parse_key
from co.e2e.casespec.model import CaseSpec, Step, call
from co.e2e.casespec.sqlexec import run_guarded

_ROOT = "/v1/gl/vouchers/"
_CF = _ROOT + "cash_flow"
_ROUTES = tuple(_ROOT + op for op in ("create", "cash_flow", "load", "void", "delete"))


def _closed_sql(year: str) -> str:
    # 总账已结账月份里未作废的一张凭证（只读挑单）。
    safe = str(int(year))
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(2), v.iperiod) + N'|' + LTRIM(RTRIM(v.csign)) + N'|'
  + CONVERT(varchar(12), v.ino_id) AS v
FROM dbo.GL_accvouch AS v
WHERE v.iyear = {safe} AND v.iperiod BETWEEN 1 AND 12 AND ISNULL(v.iflag, 0) = 0
  AND EXISTS (SELECT 1 FROM dbo.GL_mend AS m
    WHERE m.iyear = {safe} AND m.iperiod = v.iperiod AND ISNULL(m.bflag, 0) <> 0)
ORDER BY v.iperiod DESC, v.ino_id DESC;
"""


def _flow_entry(voucher: dict) -> tuple[int, float]:
    # 新建的银行凭证上挂现金流量的那条分录（费用行）：行号和金额。
    for line in voucher.get("lines") or []:
        if _flows(line):
            return int(line.get("entry") or 0), float(line.get("debit") or 0)
    raise _Fail("新建的银行凭证没有现金流量，用例前提不成立")


def _set(env: Env, key: GlKey, lines: list, dry: bool = False) -> tuple[int, dict]:
    body = {**_ident(key), "lines": lines}
    if dry:
        body["dry_run"] = True
    return _send(env, "cash_flow", body)


def _flows_of(env: Env, key: GlKey) -> list:
    rows = []
    for line in _load(env, key).get("lines") or []:
        rows.extend((int(line.get("entry") or 0),) + flow for flow in _flows(line))
    return sorted(rows, key=repr)


def _want_flows(entry: int, amounts: list[float]) -> list:
    item = _norm(cash_item())
    return sorted(((entry, item, _norm(amount), _norm(0)) for amount in amounts), key=repr)


def _expect(env: Env, key: GlKey, want: list, what: str) -> None:
    got = _flows_of(env, key)
    if got != want:
        raise _Fail(f"{what}后现金流量应为 {want}，实际 {got}"[:240])


def _ok(env: Env, key: GlKey, lines: list, rows: int, what: str) -> None:
    payload = _must(*_set(env, key, lines), 200, what)
    if payload.get("rows") != rows or payload.get("entries") != len(lines):
        raise _Fail(f"{what}响应应为 {len(lines)} 条分录 {rows} 行：{payload}"[:240])


def _cycle(env: Env, key: GlKey) -> None:
    entry, amount = _flow_entry(_load(env, key))
    item = cash_item()
    one = [{"entry": entry, "cash_flow": [{"item": item, "debit": amount}]}]
    low = round(amount * 0.4, 2)
    high = round(amount - low, 2)
    split = [{"entry": entry, "cash_flow": [{"item": item, "debit": low}, {"item": item, "debit": high}]}]
    # 预演用与现状不同的拆分：回滚后仍应是原来的一行。
    status, payload = _set(env, key, split, dry=True)
    if status != 200 or payload.get("dry_run") is not True or payload.get("mode") != "rollback":
        raise _Fail(f"预演应 200 rollback，实际 {status} {payload.get('code')} {payload.get('mode')}"[:240])
    _expect(env, key, _want_flows(entry, [amount]), "预演")
    _ok(env, key, one, 1, "设置现金流量")
    _expect(env, key, _want_flows(entry, [amount]), "设置")
    _ok(env, key, split, 2, "拆成两行")
    _expect(env, key, _want_flows(entry, [low, high]), "拆成两行")
    _mismatch(env, key, entry, item, low)
    _expect(env, key, _want_flows(entry, [low, high]), "U8 拒绝")
    _clear(env, key, _want_flows(entry, [low, high]))


def _clear(env: Env, key: GlKey, before: list) -> None:
    # 清空：账套选项要求现金流量科目必须指定项目时 U8 按合计核对拒绝（409 u8_rejected，原样不动），否则清空成功。
    status, payload = _set(env, key, [])
    if status == 409 and payload.get("code") == "u8_rejected" and "现金流量合计金额" in str(payload.get("message") or ""):
        _expect(env, key, before, "U8 拒绝清空")
        return
    if status != 200 or payload.get("rows") != 0:
        raise _Fail(f"清空应 200 或 U8 拒绝，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    _expect(env, key, [], "清空")


def _mismatch(env: Env, key: GlKey, entry: int, item: str, amount: float) -> None:
    # 只给一部分金额：U8 核对现金流量合计与凭证金额，拒绝保存。
    status, payload = _set(env, key, [{"entry": entry, "cash_flow": [{"item": item, "debit": amount}]}])
    if status != 409 or payload.get("code") != "u8_rejected":
        raise _Fail(_want(status, payload, 409, "合计不符") or f"应 u8_rejected，实际 {payload.get('code')}")


def _run(env: Env, check) -> str:
    key = _create(env, "create_bank")
    problem = ""
    try:
        check(key)
    except _Fail as exc:
        problem = str(exc)
    left = _drop_all(env, [key])
    if problem or left:
        raise _Fail("；".join(part for part in (problem, left) if part)[:240])
    return f"{key.period}期 {key.sign}-{key.no}"


def gl_cash_flow_cycle(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    reason = cash_flow_na(env, spec)
    if reason:
        return "N/A", reason
    try:
        label = _run(env, lambda key: _cycle(env, key))
    except _Fail as exc:
        return "FAIL", str(exc)[:240]
    return "PASS", f"{label} 现金流量设置、拆分、U8 拒绝不符、清空（或 U8 拒绝清空）均与预期一致，已删除"


def _void_check(env: Env, key: GlKey) -> None:
    entry, amount = _flow_entry(_load(env, key))
    _must(*_send(env, "void", _ident(key)), 200, "作废凭证")
    status, payload = _set(env, key, [{"entry": entry, "cash_flow": [{"item": cash_item(), "debit": amount}]}])
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(_want(status, payload, 409, "作废凭证录入现金流量") or f"应 state_mismatch，实际 {payload.get('code')}")
    if "作废" not in str(payload.get("message") or ""):
        raise _Fail(f"409 的说明应提到作废：{payload.get('message')}"[:240])


def gl_cash_flow_void(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    reason = cash_flow_na(env, spec)
    if reason:
        return "N/A", reason
    try:
        label = _run(env, lambda key: _void_check(env, key))
    except _Fail as exc:
        return "FAIL", str(exc)[:240]
    return "PASS", f"{label} 作废后录入现金流量 409，已删除"


def gl_cash_flow_closed(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    try:
        cell = first_cell(run_guarded(env, _closed_sql(env.today[:4]), spec.name))
        if not cell:
            return "N/A", "账套没有总账已结账月份的凭证"
        key = parse_key(cell)
        status, payload = _set(env, key, [], dry=True)
    except (ValueError, RuntimeError) as exc:
        return "FAIL", str(exc)[:240]
    if status != 409 or payload.get("code") != "period_closed":
        return "FAIL", _want(status, payload, 409, "已结账月份录入现金流量") or f"应 period_closed，实际 {payload.get('code')}"
    return "PASS", f"{key.period}期 {key.sign}-{key.no}（已结账）409 period_closed"


GL_CASH_FLOW_OPS = {
    "gl_cash_flow_cycle": gl_cash_flow_cycle,
    "gl_cash_flow_void": gl_cash_flow_void,
    "gl_cash_flow_closed": gl_cash_flow_closed,
}


def _custom(name: str) -> Step:
    return Step("custom", sql_name=name, id_from="none")


def gl_cash_flow_cases() -> list[CaseSpec]:
    # 总账写彼此互斥（gl）；新建银行凭证按类别编号（new:gl:付）。已结账月份只发预演，同样占 gl。
    bank = frozenset(("gl", "new:gl:付"))
    bad = call(_CF, (("period", "9"),), (), 400, "bad_request")
    return [
        CaseSpec("gl-voucher-cash-flow", "现金流量录入：设置、拆成两行、合计不符 U8 拒绝、清空，每步回读与请求一致",
                 (), (_custom("gl_cash_flow_cycle"),), True, data=BANK_DATA, tags=bank, routes=_ROUTES),
        CaseSpec("gl-voucher-cash-flow-void", "现金流量录入：作废凭证 409 state_mismatch",
                 (), (_custom("gl_cash_flow_void"),), True, data=BANK_DATA, tags=bank, routes=_ROUTES),
        CaseSpec("gl-voucher-cash-flow-closed", "现金流量录入：总账已结账月份 409 period_closed（预演）",
                 (), (_custom("gl_cash_flow_closed"),), True, tags=frozenset(("gl",)), routes=(_CF,)),
        CaseSpec("gl-voucher-cash-flow-bad-body", "现金流量录入不带凭证号：登录前 400", (), (bad,),
                 tags=frozenset(("probe",)), routes=(_CF,)),
    ]
