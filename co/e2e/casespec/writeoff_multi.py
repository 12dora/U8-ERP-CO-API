"""多行销售发票整张核销（arap/writeoff 及其取消）。挑单和回读 SQL 在 writeoff_multi_sql；按行核销见 writeoff_line。

ar-writeoff-multi：挑一张余额不为 0 的行恰好两行（每行 ≥ 2）的本币销售发票，和同一客户下余额不小于整张发票余额的收款单行；
  整张项由 U8 按发票行先后分摊；按行给的两项在按行核销的账套上各落在所给的行，其他账套等于按行先后分摊时合并成整张。
  1) 预演整张（按行给两项，倒序）：200 rollback，响应一项、余额 0、lines 两行，余额和核销行都不变；
  2) 整张部分核销（不带 line_id，金额 = 第一行余额 + 1）：第一行 0、第二行少 1、发票合计和收款单行各少该金额、多两条 9P 行，
     响应 lines 两行；取消后复原；
  3) 按行给两项全额核销：两行都为 0、没有负数行，响应一项；取消后复原；
  4) 超过整张发票余额 0.01：409 state_mismatch，余额不变。
挑不到单据记 N/A。核销成功之后任何一步失败，都尽力按核销号取消（writeoff.cancel_one，404 视为已取消），补偿也失败时留给快照还原。
"""

from __future__ import annotations

import re
from decimal import Decimal, InvalidOperation

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.casespec.writeoff import cancel_one
from co.e2e.casespec.writeoff_multi_sql import multi_pick_sql, multi_state_sql
from co.e2e.casespec.writeoff_run import digits_of

ROUTE = "/v1/arap/writeoff"
CANCEL = "/v1/arap/writeoff/cancel"
_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")
_INT_MAX = 2147483647
_ONE = Decimal("1")
_CENT = Decimal("0.01")
_ZERO = Decimal("0")


class _Fail(Exception):
    """本用例的核对不符；message 是原因。"""


class _Ctx:
    """一次运行：挑出的主键、核销前的状态，以及本用例做过、还没取消的核销号数字。"""

    def __init__(self, env: Env, spec: CaseSpec, ids: list[int]) -> None:
        self.env = env
        self.spec = spec
        self.receipt, self.line, self.invoice, self.first, self.second = ids
        self.before: list[Decimal] = []
        self.open_no = ""

    def state(self) -> list[Decimal]:
        # 收款单行余额、发票合计余额、第一行、第二行、发票上的 9P 行数、负数行数。
        query = multi_state_sql(self.line, self.invoice, (self.first, self.second))
        cell = first_cell(run_guarded(self.env, query, self.spec.name))
        parts = [part.strip() for part in cell.split("|")] if cell else []
        try:
            if len(parts) != 6:
                raise InvalidOperation
            return [Decimal(part) for part in parts]
        except InvalidOperation as exc:
            raise _Fail(f"余额回读不对：{parts}") from exc

    def send(self, route: str, body: dict) -> tuple[int, dict]:
        fields = auth_fields(self.env)
        fields.update(body)
        return invoke(self.env.client, route, fields)

    def ask(self, items: list[tuple[int | None, Decimal]], dry: bool = False) -> dict:
        body: dict = {
            "receipt": {"type": "ar_receipt", "id": self.receipt, "line_id": self.line},
            "items": [_item(self.invoice, line, amount) for line, amount in items],
        }
        if dry:
            body["dry_run"] = True
        return body


def _item(invoice: int, line: int | None, amount: Decimal) -> dict:
    item: dict = {"type": "sale_invoice", "id": invoice, "amount": float(amount)}
    if line is not None:
        item["line_id"] = line
    return item


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _lines(item: dict) -> list[tuple[int, Decimal]]:
    found = []
    for line in item.get("lines") or []:
        if isinstance(line, dict):
            found.append((line.get("line_id"), Decimal(str(line.get("amount")))))
    return found


def _one_item(payload: dict, what: str) -> dict:
    items = payload.get("items")
    if not isinstance(items, list) or len(items) != 1 or not isinstance(items[0], dict):
        raise _Fail(f"{what}：响应 items 应为一项（同一张发票一项），实际 {items!r}"[:200])
    return items[0]


def _expect_lines(item: dict, want: list[tuple[int, Decimal]], what: str) -> None:
    got = _lines(item)
    if got != want:
        raise _Fail(f"{what}：响应 lines 应为 {want}，实际 {got}")


def _dry(c: _Ctx) -> None:
    b = c.before
    items = [(c.second, b[3]), (c.first, b[2])]
    status, payload = c.send(ROUTE, c.ask(items, dry=True))
    if status != 200 or payload.get("mode") != "rollback":
        raise _Fail("预演应 200 rollback，实际 " + _brief(status, payload))
    detail = (payload.get("detail") or {}).get("writeoff") or {}
    item = _one_item(detail, "预演")
    if Decimal(str(item.get("remaining"))) != _ZERO:
        raise _Fail(f"预演：整张核销后余额应为 0，实际 {item.get('remaining')}")
    _expect_lines(item, [(c.first, b[2]), (c.second, b[3])], "预演")
    if c.state() != b:
        raise _Fail("预演之后余额或核销行变了")


def _write(c: _Ctx, items: list[tuple[int | None, Decimal]], what: str) -> dict:
    status, payload = c.send(ROUTE, c.ask(items))
    if status != 200:
        raise _Fail(f"{what}应 200，实际 " + _brief(status, payload))
    digits = digits_of(payload.get("cancel_no"), "AR")
    if not digits:
        raise _Fail(f"{what}：cancel_no 不是 HXAR 开头：{payload.get('cancel_no')!r}，留给快照还原")
    c.open_no = digits
    return payload


def _cancel(c: _Ctx, what: str) -> None:
    status, payload = c.send(CANCEL, {"flag": "AR", "cancel_no": "HXAR" + c.open_no})
    if status != 200:
        raise _Fail(f"{what}：取消核销应 200，实际 " + _brief(status, payload))
    c.open_no = ""
    now = c.state()
    if now != c.before:
        raise _Fail(f"{what}：取消后应回到 {c.before}，实际 {now}")


def _partial(c: _Ctx) -> None:
    b = c.before
    amount = b[2] + _ONE
    item = _one_item(_write(c, [(None, amount)], "整张部分核销"), "整张部分核销")
    _expect_lines(item, [(c.first, b[2]), (c.second, _ONE)], "整张部分核销")
    want = [b[0] - amount, b[1] - amount, _ZERO, b[3] - _ONE, b[4] + 2, _ZERO]
    now = c.state()
    if now != want:
        raise _Fail(f"整张部分核销 {amount} 后（收款单行、发票合计、两行、9P 行数、负数行数）应为 {want}，实际 {now}")
    _cancel(c, "整张部分核销")


def _full(c: _Ctx) -> None:
    b = c.before
    item = _one_item(_write(c, [(c.first, b[2]), (c.second, b[3])], "按行全额核销"), "按行全额核销")
    if Decimal(str(item.get("amount"))) != b[2] + b[3] or item.get("line_id") is not None:
        raise _Fail(f"按行全额核销：响应应为合计 {b[2] + b[3]}、line_id 为 null，实际 {item!r}"[:200])
    now = c.state()
    if now[2] != _ZERO or now[3] != _ZERO or now[5] != _ZERO or now[0] != b[0] - b[2] - b[3]:
        raise _Fail(f"按行全额核销后两行应为 0、没有负数行，实际 {now}")
    _cancel(c, "按行全额核销")


def _over(c: _Ctx) -> None:
    status, payload = c.send(ROUTE, c.ask([(None, c.before[1] + _CENT)]))
    if status == 200:
        # 意外写成了：记下核销号，失败处理里按它取消。
        c.open_no = digits_of(payload.get("cancel_no"), "AR")
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail("超过整张发票余额应 409 state_mismatch，实际 " + _brief(status, payload))
    if c.state() != c.before:
        raise _Fail("超额被拒之后余额变了")


def _ids(parts: list[str]) -> list[int]:
    if len(parts) != 5 or not all(_ID.fullmatch(part) and int(part) <= _INT_MAX for part in parts):
        raise ValueError(f"挑单返回的主键不对：{parts}")
    return [int(part) for part in parts]


def multi_run(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    cell = first_cell(run_guarded(env, multi_pick_sql(), spec.name))
    if not cell:
        return "N/A", "没有恰好两行有余额的本币销售发票和同一客户下余额够整张核销的收款单行"
    c = _Ctx(env, spec, _ids([part.strip() for part in cell.split("|")]))
    try:
        c.before = c.state()
        for step_fn in (_dry, _partial, _full, _over):
            step_fn(c)
    except (_Fail, RuntimeError, ValueError, InvalidOperation, OSError) as exc:
        note = ""
        if c.open_no:
            _gone, note = cancel_one(env, "AR", c.open_no)
        return "FAIL", f"发票 {c.invoice}：{exc}{'；' + note if note else ''}"[:300]
    return "PASS", f"发票 {c.invoice}（行 {c.first}、{c.second}）：预演、整张部分核销、按行全额核销各为一项，取消后复原；超额 409"


WRITEOFF_MULTI_OPS = {"hxm_multi_ar": multi_run}


def writeoff_multi_cases() -> list[CaseSpec]:
    # 同一侧的核销、取消核销在桥里串行（arap:writeoff:AR）；标签与 ar-writeoff 相交，调度上也不同时跑。
    title = "多行销售发票整张核销：部分 / 全额、预演都按行先后落账，按行给全额与整张结果相同，取消后复原；超额 409"
    return [
        CaseSpec(
            "ar-writeoff-multi",
            title,
            (),
            (Step("custom", sql_name="hxm_multi_ar", id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("w:ar_receipt", "w:sale_invoice")),
            routes=(ROUTE, CANCEL),
        )
    ]
