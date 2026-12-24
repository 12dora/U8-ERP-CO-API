"""整条业务链里应收、应付共用的各步（chain_sale、chain_purchase 用）：账套条件、发票审核、制单、收付款、核销、红票对冲。

两侧流程相同，只差单据类型和余额方向：余额按正常方向记（应收借方、应付贷方为正），收付款单和红字单据为负。
每一步都是 Chain 的一个 stage：核对往来单位的登记行、余额、凭证行和单据自己的未核销余额，撤回时逐项复原。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal
from typing import NamedTuple

from co.client.u8co_kinds import ARAP_AUDIT_KINDS
from co.e2e.casespec.arap_proc_more import _offset
from co.e2e.casespec.arap_zd_engine_sql import pick_cash_item_sql
from co.e2e.casespec.chain_base import ANY, MORE, Chain
from co.e2e.casespec.chain_sql import (
    READY_COLS,
    VOUCHER_COLS,
    DocNo,
    close_watch,
    control_sql,
    doc_no_sql,
    fund_sql,
    open_watch,
    ready_sql,
    voucher_sql,
)
from co.e2e.casespec.notes_util import _NO_CASH
from co.e2e.casespec.refund_voucher_sql import _PZ
from co.e2e.casespec.stock_plus import _dec, _Fail, _NotApplicable, _Run

CREATE = "/v1/vouchers/create"
VERIFY = "/v1/vouchers/verify"
VOUCHER = "/v1/arap/voucher"
DROP = "/v1/arap/voucher/delete"
WRITEOFF = "/v1/arap/writeoff"
UNDO_WRITEOFF = "/v1/arap/writeoff/cancel"
RED_OFFSET = "/v1/arap/red_offset"
UNDO_PROCESS = "/v1/arap/process/cancel"
MEMO = "CO桥回归整链"
_CENT = Decimal("0.01")
# 核销规则按位：1 部门、2 业务员。本链各单据的部门、业务员相同，其余条件（合同、订单等）收付款单上没有。
_RULE_BITS = 3
_NAMES = {"AR": ("应收", "收入", "ar_receipt", "收款单"), "AP": ("应付", "采购", "ap_payment", "付款单")}


class Money(NamedTuple):
    """单据币种：cur 为空表示本位币。"""

    cur: str = ""
    rate: Decimal = Decimal(1)

    def home(self, amount: Decimal) -> Decimal:
        return (amount * self.rate).quantize(_CENT, rounding=ROUND_HALF_UP)

    def head(self) -> dict:
        return {"cexch_name": self.cur, "iExchRate": float(self.rate)} if self.cur else {}


class Party(NamedTuple):
    flag: str
    code: str
    dept: str
    person: str
    money: Money


class Fund(NamedTuple):
    """银行科目、结算方式，以及现金流量项目推不出时用的项目编码（可空）。"""

    bank: str
    settle: str
    cash: str


class Bill(NamedTuple):
    """往来明细里的一张单据：观察名、类型、主键、单号，正常方向的原币和本币金额（收付款单为负），发票行主键。"""

    name: str
    kind: str
    doc: int
    no: DocNo
    fc: Decimal
    home: Decimal
    line: int = 0


def ready(run: _Run, flag: str, money: Money, taxed: bool) -> Fund:
    """写入之前核对账套条件，缺一项记 N/A。"""
    side, income_name, _kind, _title = _NAMES[flag]
    parts = run.pick(ready_sql(flag, run.env.today, money.cur), READY_COLS)
    if parts is None:
        raise _Fail(f"回读不到{side}一侧的账套条件")
    closed, controlled, income, tax, pending, rule = parts
    cur = money.cur or "本位币"
    problems = (
        (closed != "0", "本月相关模块或总账已结账"),
        (controlled == "0", f"没有核算{cur}的{side}受控末级科目，未使用{side}款管理或不做该币种往来"),
        (income != "1", f"没有设置{income_name}科目（对方科目设置、基本科目设置都没有）"),
        (taxed and tax != "1", "没有设置税金科目（对方科目设置、基本科目设置都没有）"),
        (pending != "0", f"账套里有 {pending} 张未审核的收款单，U8 不允许取消核销"),
        (int(_dec(rule)) & ~_RULE_BITS != 0, f"{side}核销规则 {rule} 含部门、业务员以外的条件，本链的收付款单不带"),
    )
    for bad, why in problems:
        if bad:
            raise _NotApplicable("账套" + why.removeprefix("账套"))
    found = run.pick(fund_sql(flag, run.env.today[:4], money.cur), 2)
    if found is None:
        raise _NotApplicable(f"账套没有核算{cur}、不带其他辅助核算的末级银行科目，或没有结算方式")
    return Fund(found[0], found[1], run.cell(pick_cash_item_sql()))


def doc_no(run: _Run, kind: str, doc: int) -> DocNo:
    parts = run.pick(doc_no_sql(kind, doc), 2)
    if parts is None:
        raise _Fail(f"读不到 {kind} {doc} 的单号")
    return DocNo(*parts)


def audit(chain: Chain, party: Party, name: str, ids: tuple[str, int, int]) -> Bill:
    """发票应收（应付）审核。name 是发票的观察名，ids 是（单据类型, 主键, 行主键）。"""
    kind, doc, line = ids
    side = _NAMES[party.flag][0]
    fc, home = chain.value(name + ".total"), chain.value(name + ".home")

    def act() -> None:
        chain.run.ok(VERIFY, {"type": kind, "id": doc, "action": "arap_verify"}, side + "审核")
        chain.run.undo.append((VERIFY, {"type": kind, "id": doc, "action": "arap_unverify"}, side + "弃审"))

    moves = {f"{name}.{party.flag.lower()}_audited": 1, "ledger.docs": 1, "ledger.balance": home, "ledger.balance_fc": fc}
    chain.stage(side + "审核", act, moves)
    return watch_bill(chain, party, Bill(name, kind, doc, doc_no(chain.run, kind, doc), fc, home, line))


def watch_bill(chain: Chain, party: Party, bill: Bill) -> Bill:
    chain.add(open_watch(bill.name + "_open", party.flag, bill.no), fc=bill.fc, home=bill.home)
    return bill


# ---- 制单 ----


def _make(run: _Run, party: Party, bills: list[Bill], cash: str) -> str:
    ref: dict = {"type": bills[0].kind}
    refs = [{"type": bill.kind, "id": bill.doc} for bill in bills]
    one = {**ref, "id": bills[0].doc} if len(bills) == 1 else {**ref, "ids": refs}
    body = {"flag": party.flag, "digest": MEMO, **one}
    status, payload = run.send(VOUCHER, body)
    hit = _NO_CASH.search(str(payload.get("message") or "")) if status == 409 else None
    if hit is not None and cash:
        status, payload = run.send(VOUCHER, {**body, "cash_items": {hit.group(1): cash}})
    if status != 200:
        raise _Fail(f"制单：{status} {payload.get('code')} {payload.get('message')}"[:240])
    pz = str(payload.get("pz_id") or "")
    if _PZ.fullmatch(pz) is None:
        raise _Fail("制单响应没有外部业务号：" + pz[:40])
    # 取消制单的 type 只收发票；单张应收应付单、收付款单不传，按凭证的外部业务号找单据。
    kept = {**ref, "ids": refs} if len(bills) > 1 else ref if bills[0].kind in ARAP_AUDIT_KINDS else {}
    drop = {"flag": party.flag, "pz_id": pz, **kept}
    run.undo.append((DROP, drop, "取消制单"))
    return pz


def _voucher_moves(run: _Run, party: Party, bills: list[Bill], pz: str) -> dict:
    """核对一张借贷平、来源就是这些单据、往来净额等于单据金额的凭证；返回往来各列应有的变动。"""
    parts = run.pick(voucher_sql(party.flag, pz, party.code, tuple(bill.no for bill in bills)), VOUCHER_COLS)
    if parts is None:
        raise _Fail(f"回读不到凭证 {pz}")
    rows, vouchers, debit, credit, foreign, own, net, net_fc = (_dec(part) for part in parts)
    home, fc = sum((bill.home for bill in bills), Decimal(0)), sum((bill.fc for bill in bills), Decimal(0))
    if rows < 2 or vouchers != 1 or debit != credit or foreign != 0 or own < 1:
        raise _Fail(f"凭证 {pz}：{rows} 行、{vouchers} 张、借 {debit} 贷 {credit}、来源不符 {foreign} 行、往来 {own} 行")
    if net != home or (party.money.cur and net_fc != fc):
        raise _Fail(f"凭证 {pz} 的往来净额应为 {home}（原币 {fc}），实际 {net}（原币 {net_fc}）")
    return {"ledger.vouchered": len(bills), "ledger.gl_rows": own}


def voucher(chain: Chain, party: Party, bills: list[Bill], cash: str = "") -> str:
    """一张或多张单据制一张凭证；收付款单另核对表头的凭证号。"""
    fund = {f"{bill.name}.vouchered": 1 for bill in bills if bill.kind in ("ar_receipt", "ap_payment")}

    def moves(pz: str) -> dict:
        return {**_voucher_moves(chain.run, party, bills, pz), **fund}

    return chain.stage("制单", lambda: _make(chain.run, party, bills, cash), moves)


# ---- 收付款和核销 ----


def pay(chain: Chain, party: Party, fund: Fund, against: list[Bill]) -> Bill:
    """新建并审核一张收款单（付款单），金额等于要核销的单据合计。"""
    run, money = chain.run, party.money
    _side, _income, kind, title = _NAMES[party.flag]
    amount = sum((bill.fc for bill in against), Decimal(0))
    control = run.cell(control_sql(party.flag, against[0].no))
    if not control:
        raise _Fail(f"{against[0].kind} {against[0].doc} 的往来明细没有科目")
    aux = {key: value for key, value in (("cDeptCode", party.dept), ("cPerson", party.person)) if value}
    head = {"cDwCode": party.code, "cCode": fund.bank, "cSSCode": fund.settle, "dVouchDate": run.env.today,
            "cDigest": MEMO, **aux, **money.head()}
    line = {"iType": 0, "cKm": control, "iAmt_f" if money.cur else "iAmt": float(amount)}

    def act() -> int:
        doc = run.made(CREATE, {"type": kind, "head": head, "lines": [line]}, "新建" + title)
        run.drop(kind, doc)
        run.ok(VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + title)
        run.unverify(kind, doc)
        return doc

    home = money.home(amount)
    moves = {"ledger.docs": 1, "ledger.closes": 1, "ledger.balance": -home, "ledger.balance_fc": -amount}
    doc = chain.stage(title, act, moves)
    chain.add(close_watch("fund", doc), audited=1, vouchered=0, open_fc=amount)
    return Bill("fund", kind, doc, doc_no(run, kind, doc), -amount, -home)


def writeoff(chain: Chain, party: Party, paid: Bill, against: list[Bill]) -> str:
    """整张核销：收付款单和各单据的余额都归零。外币的本币余额按收付款单汇率核销，尾差留给期末汇兑损益，不核对；
    收付款单自身冲减行算不算进往来单位合计由 U8 的行标志决定，合计只核对撤回后复原。"""
    run = chain.run
    items = [{"type": bill.kind, "id": bill.doc, "amount": float(bill.fc)} for bill in against]

    def act() -> str:
        payload = run.ok(WRITEOFF, {"receipt": {"type": paid.kind, "id": paid.doc}, "items": items}, "核销")
        number = str(payload.get("cancel_no") or "")
        if not number.startswith("HX" + party.flag):
            raise _Fail(f"核销响应的核销号不对：{number[:40] or '空'}")
        run.undo.append((UNDO_WRITEOFF, {"flag": party.flag, "cancel_no": number}, "取消核销"))
        return number

    moves: dict = {"ledger.procs": MORE, "ledger.balance": ANY, "ledger.balance_fc": ANY, "fund.open_fc": paid.fc}
    for bill in against:
        moves[f"{bill.name}_open.fc"] = -bill.fc
        moves[f"{bill.name}_open.home"] = ANY if party.money.cur else -bill.home
    return chain.stage("核销", act, moves)


def red_offset(chain: Chain, party: Party, red: Bill, blue: Bill) -> str:
    """红字发票对冲同一往来单位的蓝字发票，金额为红票全额。"""
    amount = -red.fc
    pair = [[bill.no.vouch_type, bill.no.code, str(bill.line)] for bill in (red, blue)]
    moves = {"ledger.procs": MORE, f"{red.name}_open.fc": amount, f"{red.name}_open.home": -red.home,
             f"{blue.name}_open.fc": -amount, f"{blue.name}_open.home": red.home}
    return chain.stage("红票对冲", lambda: _offset(chain.run, (party.flag, party.code), pair[0], pair[1], amount), moves)
