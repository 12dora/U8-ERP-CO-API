"""总账红字凭证：负数金额、合计为负数或 0，数量、原币随金额同号；新增、修改后核对库里的行，作废 → 取消作废后行不变，再作废删除。

gl-voucher-red-cycle：转账凭证两边都是红字（合计负数），账套有不带辅助核算的数量科目、外币科目时各加一组红字分录（没有时该组
  不做，说明里写明）；修改为两条借方一正一负（合计 0）。
gl-voucher-red-cash：银行凭证红字，现金流量也是负数，GL_CashTable 照记。
步骤 kind 为 "custom"（GL_RED_OPS 并入 ops_run），每条用例作废并删除自己新建的凭证。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal

from co.e2e.casespec.assertutil import first_cell, sql_cells
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_voucher_sql import GlKey, cash_item, gl_key
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.testdata import SIGN_BANK, SIGN_TRANSFER, gl_sign
from co.e2e.testdata import value as td

_ROUTE = "/v1/gl/vouchers/"
_DIGEST = "CO桥回归红字"
_RATE = 7
_COLUMNS = ("md", "mc", "nd_s", "nc_s", "md_f", "mc_f")
_DATA = ("gl.expense_account", "gl.expense_dept", "gl.payable_account", SIGN_TRANSFER)
_CASH_DATA = _DATA + ("gl.bank_account", "gl.cash_flow_item", SIGN_BANK)
# 不带任何辅助核算、非现金银行、非受控的末级科目。
_PLAIN = (
    "c.bend = 1 AND ISNULL(c.bclose, 0) = 0 AND ISNULL(c.bdept, 0) = 0 AND ISNULL(c.bperson, 0) = 0"
    " AND ISNULL(c.bcus, 0) = 0 AND ISNULL(c.bsup, 0) = 0 AND ISNULL(c.bitem, 0) = 0 AND ISNULL(c.bCashItem, 0) = 0"
    " AND ISNULL(c.bbank, 0) = 0 AND ISNULL(c.bcash, 0) = 0 AND ISNULL(c.cother, N'') = N''"
)


def _line(account: str, side: str, amount: int, **extra) -> dict:
    return {"account": account, "digest": _DIGEST, side: amount, **extra}


def _expense(amount: int, **extra) -> dict:
    return _line(td("gl.expense_account"), "debit", amount, dept=td("gl.expense_dept"), **extra)


def _payable(amount: int) -> dict:
    return _line(td("gl.payable_account"), "credit", amount)


def _expected(line: dict) -> tuple[Decimal, ...]:
    """一条请求分录在 GL_accvouch 里应有的 md、mc、nd_s、nc_s、md_f、mc_f。"""
    debit = "debit" in line
    amount = Decimal(line["debit"] if debit else line["credit"])
    qty = Decimal(line.get("qty", 0))
    fc = (amount / line["rate"]).quantize(Decimal("0.01"), ROUND_HALF_UP) if "rate" in line else Decimal(0)
    zero = Decimal(0)
    sides = ((amount, zero), (qty, zero), (fc, zero)) if debit else ((zero, amount), (zero, qty), (zero, fc))
    return tuple(value for pair in sides for value in pair)


def _where(env: Env, key: GlKey) -> str:
    return f"v.iyear = {int(env.today[:4])} AND v.iperiod = {key.period} AND v.csign = N'{key.sign}' AND v.ino_id = {key.no}"


def _rows(env: Env, spec: CaseSpec, key: GlKey) -> list[tuple[Decimal, ...]]:
    cells = " + N'|' + ".join(f"CONVERT(varchar(40), CONVERT(decimal(19, 4), ISNULL(v.{col}, 0)))" for col in _COLUMNS)
    query = f"SET NOCOUNT ON;\nSELECT N'ROW:' + {cells} AS v FROM dbo.GL_accvouch AS v WHERE {_where(env, key)} ORDER BY v.inid;\n"
    return [tuple(Decimal(part) for part in cell.split("|")) for cell in sql_cells(run_guarded(env, query, spec.name))]


def _cash(env: Env, spec: CaseSpec, key: GlKey) -> list[tuple[Decimal, ...]]:
    query = (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(40), CONVERT(decimal(19, 4), ISNULL(c.md, 0))) + N'|'"
        " + CONVERT(varchar(40), CONVERT(decimal(19, 4), ISNULL(c.mc, 0))) AS v FROM dbo.GL_CashTable AS c"
        f" WHERE c.iyear = {int(env.today[:4])} AND c.iPeriod = {key.period} AND c.iNo_id = {key.no}"
        f" AND c.iSignSeq = (SELECT TOP (1) s.isignseq FROM dbo.dsign AS s WHERE s.csign = N'{key.sign}') ORDER BY c.inid;\n"
    )
    return [tuple(Decimal(part) for part in cell.split("|")) for cell in sql_cells(run_guarded(env, query, spec.name))]


def _call(env: Env, op: str, body: dict, want: int = 200) -> dict:
    fields = auth_fields(env)
    fields.update(body)
    status, payload = invoke(env.client, _ROUTE + op, fields)
    if status != want:
        raise RuntimeError(f"{op} {status} {payload.get('code')} {payload.get('message')}"[:200])
    return payload


def _ref(key: GlKey) -> dict:
    return {"period": key.period, "sign": key.sign, "no": key.no}


def _stored(env: Env, spec: CaseSpec, key: GlKey, lines: list[dict], label: str) -> None:
    got, want = _rows(env, spec, key), [_expected(line) for line in lines]
    if got != want:
        raise RuntimeError(f"{label}库里的行 {got} 期望 {want}"[:220])
    flows = [flow for line in lines for flow in line.get("cash_flow", [])]
    wanted = [(Decimal(flow.get("debit", 0)), Decimal(flow.get("credit", 0))) for flow in flows]
    cash = _cash(env, spec, key)
    if cash != wanted:
        raise RuntimeError(f"{label}现金流量 {cash} 期望 {wanted}"[:220])


def _gone(env: Env, spec: CaseSpec, key: GlKey) -> None:
    _call(env, "void", _ref(key))
    _call(env, "delete", _ref(key))
    _call(env, "load", _ref(key), 404)
    if _rows(env, spec, key) or _cash(env, spec, key):
        raise RuntimeError("删除后库里仍有凭证行或现金流量")


def _cleanup(env: Env, key: GlKey) -> str:
    notes = []
    for op in ("void", "delete"):
        try:
            _call(env, op, _ref(key))
        except (RuntimeError, OSError, ValueError) as exc:
            notes.append(str(exc)[:60])
    return "补偿作废删除：" + ("；".join(notes) or "已删除")


def _cycle(env: Env, spec: CaseSpec, sign: str, made: list[dict], changed: list[dict]) -> tuple[str, str]:
    head = {"sign": sign, "date": env.today}
    created = _call(env, "create", {"head": head, "lines": made})
    key = gl_key(created.get("period"), created.get("sign"), created.get("no"))
    try:
        _stored(env, spec, key, made, "新增后")
        _call(env, "update", dict(_ref(key), head=head, lines=changed))
        _stored(env, spec, key, changed, "修改后")
        _call(env, "void", _ref(key))
        _call(env, "unvoid", _ref(key))
        _stored(env, spec, key, changed, "取消作废后")
        _gone(env, spec, key)
    except (RuntimeError, ValueError) as exc:
        return "FAIL", (_cleanup(env, key) + "；" + str(exc))[:240]
    return "PASS", f"{sign}-{key.no} 红字新增、修改、作废还原、删除核对通过"


def _pick(env: Env, spec: CaseSpec, extra: str, value: str) -> str:
    query = (
        f"SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + {value} AS v FROM dbo.code AS c"
        f" WHERE c.iyear = {int(env.today[:4])} AND {_PLAIN} AND {extra} ORDER BY c.ccode;\n"
    )
    return first_cell(run_guarded(env, query, spec.name))


def _extra_lines(env: Env, spec: CaseSpec) -> tuple[list[dict], str]:
    """数量科目、外币科目各一组红字分录（对方应付科目）。"""
    lines: list[dict] = []
    missing = []
    qty = _pick(env, spec, "ISNULL(c.cmeasure, N'') <> N'' AND ISNULL(c.cexch_name, N'') = N''", "c.ccode")
    if qty:
        lines += [_line(qty, "debit", -4, qty=-2), _payable(-4)]
    else:
        missing.append("数量科目")
    fx = _pick(env, spec, "ISNULL(c.cexch_name, N'') <> N'' AND ISNULL(c.cmeasure, N'') = N''", "c.ccode + N'|' + c.cexch_name")
    account, _, currency = fx.partition("|")
    if currency:
        lines += [_line(account, "debit", -_RATE, currency=currency, rate=_RATE), _payable(-_RATE)]
    else:
        missing.append("外币科目")
    return lines, ("；没有" + "、".join(missing) + "，对应分录未做") if missing else ""


def gl_red(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    extra, note = _extra_lines(env, spec)
    made = [_expense(-5), _payable(-5), *extra]
    changed = [_expense(3), _expense(-3)]
    status, detail = _cycle(env, spec, gl_sign(SIGN_TRANSFER), made, changed)
    return status, (detail + note)[:240]


def _cash_lines(amount: int) -> list[dict]:
    expense = _expense(amount, cash_flow=[{"item": cash_item(), "debit": amount}])
    return [expense, _line(td("gl.bank_account"), "credit", amount)]


def gl_red_cash(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    return _cycle(env, spec, gl_sign(SIGN_BANK), _cash_lines(-1), _cash_lines(-2))


GL_RED_OPS = {"gl_red": gl_red, "gl_red_cash": gl_red_cash}


def gl_red_cases() -> list[CaseSpec]:
    routes = tuple(_ROUTE + op for op in ("create", "update", "void", "unvoid", "delete", "load"))
    cases = (
        ("gl-voucher-red-cycle", "总账红字凭证：合计负数和 0，数量、原币同号，修改、作废还原、删除", "gl_red", _DATA, "转"),
        ("gl-voucher-red-cash", "总账红字银行凭证：现金流量为负数，修改、作废还原、删除", "gl_red_cash", _CASH_DATA, "付"),
    )
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, data=data,
                 tags=frozenset(("gl", "new:gl:" + sign)), routes=routes)
        for name, title, op, data, sign in cases
    ]
