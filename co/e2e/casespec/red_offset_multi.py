"""多行蓝字发票的红票对冲（arap/red_offset，按处理号 arap/process/cancel 取消）。挑单和回读 SQL 在 red_offset_multi_sql。

ar-red-offset-multi：挑一张余额不为 0 的行恰好两行（每行 ≥ 2）的本币蓝字销售发票，和同一客户下只有一行负余额、绝对值
  不小于第一行余额 + 1 的红字应收单 / 销售发票。U8 的 AP_JZ_Red 与核销一样按行先后分摊（不看 iinvid），桥把同一张单据的
  各项合并成一个 vouch，按同样顺序算期望再核对。
  1) 预演整张（不带 line_id，金额 = 第一行余额 + 1）：200 rollback，blue_rows 两行（第一行全额、第二行 1），余额不变；
  2) 预演只给第二行 1.00：blue_rows 落在第一行（1.00），余额不变；
  3) 执行整张（同 1）：第一行 0、第二行少 1、红字合计加该金额、蓝字上多两条 9N 行、没有负数行，红字应收单表头余额的
     绝对值少该金额；按处理号取消后全部复原（含表头余额）。
挑不到单据记 N/A。执行成功之后任何一步失败，都尽力按处理号取消，补偿也失败时留给快照还原。
"""

from __future__ import annotations

import re
from decimal import Decimal, InvalidOperation

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.red_offset_multi_sql import red_multi_pick_sql, red_multi_state_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke

ROUTE = "/v1/arap/red_offset"
CANCEL = "/v1/arap/process/cancel"
_NO = re.compile(r"^HRAR[0-9]{1,20}\Z")
_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")
_INT_MAX = 2147483647
_ONE = Decimal("1")
_ZERO = Decimal("0")


class _Fail(Exception):
    """本用例的核对不符；message 是原因。"""


class _Ctx:
    """一次运行：挑出的单据、核销前的状态，以及本用例做过、还没取消的处理号。"""

    def __init__(self, env: Env, spec: CaseSpec, parts: list[str]) -> None:
        self.env = env
        self.spec = spec
        self.dw, btype, bcode, first, second, rtype, rcode = parts
        self.blue = (btype, bcode)
        self.red = (rtype, rcode)
        self.first, self.second = _line(first), _line(second)
        self.before: list[Decimal] = []
        self.open_no = ""

    def state(self) -> list[Decimal]:
        # 蓝字合计、第一行、第二行、红字合计、蓝字上的 9N 行数、负数行数、红字应收单表头余额（发票为 0）。
        query = red_multi_state_sql(self.dw, self.blue, (self.first, self.second), self.red)
        cell = first_cell(run_guarded(self.env, query, self.spec.name))
        parts = [part.strip() for part in cell.split("|")] if cell else []
        try:
            if len(parts) != 7:
                raise InvalidOperation
            return [Decimal(part) for part in parts]
        except InvalidOperation as exc:
            raise _Fail(f"余额回读不对：{parts}") from exc

    def send(self, route: str, body: dict) -> tuple[int, dict]:
        fields = auth_fields(self.env)
        fields.update(body)
        return invoke(self.env.client, route, fields)

    def ask(self, amount: Decimal, line: int | None, dry: bool) -> dict:
        blue: dict = {"type": self.blue[0], "id": self.blue[1], "amount": float(amount)}
        if line is not None:
            blue["line_id"] = line
        body: dict = {
            "flag": "AR",
            "partner": self.dw,
            "red": [{"type": self.red[0], "id": self.red[1], "amount": float(amount)}],
            "blue": [blue],
        }
        if dry:
            body["dry_run"] = True
        return body


def _line(text: str) -> int:
    if _ID.fullmatch(text) is None or int(text) > _INT_MAX:
        raise ValueError(f"挑单返回的行号不对：{text}")
    return int(text)


def _text(values: list[Decimal]) -> str:
    return "|".join(str(value) for value in values)


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _rows(body: dict) -> list[tuple[object, Decimal]]:
    found = []
    for row in body.get("blue_rows") or []:
        if isinstance(row, dict):
            found.append((row.get("line_id"), Decimal(str(row.get("amount")))))
    return found


def _dry(c: _Ctx, amount: Decimal, line: int | None, want: list[tuple[int, Decimal]], what: str) -> None:
    status, payload = c.send(ROUTE, c.ask(amount, line, True))
    if status != 200 or payload.get("mode") != "rollback":
        raise _Fail(f"{what}应 200 rollback，实际 " + _brief(status, payload))
    got = _rows((payload.get("detail") or {}).get("red_offset") or {})
    if got != want:
        raise _Fail(f"{what}：blue_rows 应为 {want}，实际 {got}")
    if c.state() != c.before:
        raise _Fail(f"{what}之后余额或处理行变了")


def _real(c: _Ctx) -> None:
    b = c.before
    amount = b[1] + _ONE
    status, payload = c.send(ROUTE, c.ask(amount, None, False))
    if status != 200:
        raise _Fail("执行整张红票对冲应 200，实际 " + _brief(status, payload))
    no = str(payload.get("cancel_no") or "")
    if _NO.fullmatch(no) is None:
        raise _Fail(f"处理号应以 HRAR 开头，实际 {no[:30] or '空'}，留给快照还原")
    c.open_no = no
    head = b[6] if b[6] == _ZERO else (b[6] - amount if b[6] > _ZERO else b[6] + amount)
    want = [b[0] - amount, _ZERO, b[2] - _ONE, b[3] + amount, b[4] + 2, _ZERO, head]
    now = c.state()
    if now != want:
        raise _Fail(f"红票对冲 {amount} 后（蓝字合计、两行、红字合计、9N 行数、负数行数、红字表头余额）应为 {_text(want)}，"
                    f"实际 {_text(now)}")
    status, payload = c.send(CANCEL, {"flag": "AR", "cancel_no": no})
    if status != 200:
        raise _Fail("取消处理应 200，实际 " + _brief(status, payload))
    c.open_no = ""
    now = c.state()
    if now != b:
        raise _Fail(f"取消后应回到 {_text(b)}，实际 {_text(now)}")


def _compensate(c: _Ctx) -> str:
    try:
        status, payload = c.send(CANCEL, {"flag": "AR", "cancel_no": c.open_no})
    except (RuntimeError, ValueError, OSError) as exc:
        return f"补偿取消 {c.open_no} 出错：{str(exc)[:60]}，留给快照还原"
    if status == 200:
        return f"已补偿取消 {c.open_no}"
    return f"补偿取消 {c.open_no} {_brief(status, payload)}，留给快照还原"


def red_multi_run(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    cell = first_cell(run_guarded(env, red_multi_pick_sql(), spec.name))
    parts = [part.strip() for part in cell.split("|")] if cell else []
    if len(parts) != 7:
        return "N/A", "没有恰好两行有余额的本币蓝字销售发票和同一客户下单行、余额够的红字单据"
    c = _Ctx(env, spec, parts)
    try:
        c.before = c.state()
        b = c.before
        _dry(c, b[1] + _ONE, None, [(c.first, b[1]), (c.second, _ONE)], "预演整张")
        _dry(c, _ONE, c.second, [(c.first, _ONE)], "预演只给第二行")
        _real(c)
    except (_Fail, RuntimeError, ValueError, InvalidOperation, OSError) as exc:
        note = _compensate(c) if c.open_no else ""
        return "FAIL", f"发票 {c.blue[1]}：{exc}{'；' + note if note else ''}"[:300]
    return "PASS", f"发票 {c.blue[1]}（行 {c.first}、{c.second}）：预演、执行都按行先后分摊，取消后复原"


RED_MULTI_OPS = {"red_multi_ar": red_multi_run}


def red_multi_cases() -> list[CaseSpec]:
    # 红票对冲与核销同一侧串行（arap:writeoff:AR）；标签与 arap-red-offset-cycle 的蓝字发票相交。
    title = "多行蓝字发票红票对冲：同一张发票合并成一个 vouch，预演整张 / 只给第二行都按行先后分摊，执行后按处理号取消复原"
    return [
        CaseSpec(
            "ar-red-offset-multi",
            title,
            (),
            (Step("custom", sql_name="red_multi_ar", id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("w:sale_invoice", "w:ar_bill")),
            routes=(ROUTE, CANCEL),
        )
    ]
