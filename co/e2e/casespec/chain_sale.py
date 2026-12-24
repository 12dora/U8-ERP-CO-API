"""销售一侧的整条业务链：每条用例自建单据，在同一批单据上走完全程，每步核对落库的行和上游累计列，再逐步退回。

chain-sale-domestic：销售订单 2 个 → 发货单 → 销售出库单（审核）→ 销售发票（复核）→ 应收审核 → 制单 → 收款单 → 核销，再倒序退回。
chain-sale-foreign：外币、税率 0（普通发票）；发票价税合计比订单少一笔运保费，差额另立外币应收单（两行对方科目），两张单据合并制一张
  凭证，收款单收全额并一次核销两张。客户、币种、汇率、对方科目照账套里已制单的外币发票和同币种手工应收单取（arap_voucher_bill 的挑单）。
chain-sale-foreign-taxed：同上，税率取账套缺省税率；账套没有销项税科目时 N/A。
chain-sale-return：订单到应收审核同上，再退 1 个：退货单（已开票）→ 红字销售出库 → 红字发票 → 应收审核 → 与蓝字发票红票对冲，倒序退回。

账套条件（本月未结账、往来与收入科目、银行科目、没有未审核的收款单、核销规则）在第一次写入之前核对，不满足记 N/A。
蓝字发票复核又弃复后 U8 可能不让删（chain_base 模块说明），这时发票和上游单据留给快照还原，说明里写明。
步骤 kind 为 "custom"，sql_name 是操作名（CHAIN_SALE_OPS 并入 ops_run）；SQL 在 chain_sql。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from typing import NamedTuple

from co.e2e.account_values import tax_rate
from co.e2e.casespec import arap_voucher_bill as avb
from co.e2e.casespec import arap_voucher_bill_sql as avb_sql
from co.e2e.casespec.chain_arap import (
    CREATE,
    DROP,
    RED_OFFSET,
    UNDO_PROCESS,
    UNDO_WRITEOFF,
    VERIFY,
    VOUCHER,
    WRITEOFF,
    Bill,
    Money,
    Party,
    audit,
    doc_no,
    pay,
    ready,
    red_offset,
    voucher,
    watch_bill,
    writeoff,
)
from co.e2e.casespec.chain_base import DELETE, Chain
from co.e2e.casespec.chain_sql import (
    dispatch_watch,
    invoice_type_sql,
    ledger_watch,
    out_watch,
    sale_invoice_watch,
    so_watch,
    stock_watch,
)
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_blue_red_sql import blue_line_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _doc_id, _Fail, _guard, _NotApplicable, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import disp_line_sql, safe_lot, so_line_sql

GEN = "/v1/vouchers/generate"
QTY = 2
_PRICE = 100
_FX_PRICE = 1000
_ORDINARY = "27"
_NO_STOCK = "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"


class SalePlan(NamedTuple):
    """parts：客户、销售类型、部门、业务员、存货、仓库；price 为原币含税单价；bill_total 为发票价税合计（None 照订单）。"""

    parts: list[str]
    price: int
    tax: int | float
    vouch_type: str
    money: Money = Money()
    bill_total: Decimal | None = None

    def party(self) -> Party:
        return Party("AR", self.parts[0], self.parts[2], self.parts[3], self.money)


class SaleDocs(NamedTuple):
    dispatch: int
    line: str
    invoice: int
    invoice_line: int


def verified(run: _Run, kind: str, doc: int, what: str) -> int:
    run.ok(VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + what)
    run.unverify(kind, doc)
    return doc


def _invoice(run: _Run, body: dict, what: str) -> tuple[int, int]:
    """参照生成销售发票并复核；返回（主键, 行主键）。"""
    inv = run.made(GEN, body, what)
    run.drop("sale_invoice", inv)
    verified(run, "sale_invoice", inv, what)
    line = run.cell(blue_line_sql(str(inv))).split("|")[0]
    if not line.isdigit():
        raise _Fail(what + "没有明细行")
    return inv, int(line)


def sale_docs(chain: Chain, plan: SalePlan) -> SaleDocs:
    """销售订单 → 发货单 → 销售出库单 → 销售发票，都审核（复核）。"""
    run, wh = chain.run, safe_lot(plan.parts[5])
    head = {"iTaxRate": plan.tax, **plan.money.head()}
    so = chain.stage("销售订单", lambda: _sale_order(run, plan.parts, QTY, head, plan.price))
    chain.add(so_watch(run.cell(so_line_sql(str(so)))), qty=QTY, audited=1, shipped=0, returned=0, invoiced=0)
    dl, line = chain.stage("发货单", lambda: _dispatch(run, so, wh, QTY, ""), {"so.shipped": QTY})
    chain.add(dispatch_watch("dl", line), qty=QTY, audited=1, out=0, invoiced=0, returned=0, returned_billed=0)
    out = chain.stage(
        "销售出库单", lambda: verified(run, "sale_out", _sale_out(run, dl, line, [(QTY, "", "")]), "销售出库单"),
        {"dl.out": QTY, "stock.qty": -QTY},
    )
    chain.add(out_watch("out", out), qty=QTY, audited=1, invoiced=0)
    total = plan.bill_total if plan.bill_total is not None else Decimal(plan.price * QTY)
    row: dict = {"source_line_id": int(line), "quantity": QTY}
    if plan.bill_total is not None:
        row["isum"] = float(total)
    body = {"type": "sale_invoice", "id": dl, "head": {"cvouchtype": plan.vouch_type}, "lines": [row]}
    inv, inv_line = chain.stage("销售发票", lambda: _invoice(run, body, "销售发票"),
                                {"so.invoiced": QTY, "dl.invoiced": QTY, "out.invoiced": QTY})
    # 外币发票的本币价税合计由 U8 按行折算，尾差不核对；之后各步都以落库的值为准。
    home = {} if plan.money.cur else {"home": total}
    chain.add(sale_invoice_watch("inv", inv), qty=QTY, audited=1, ar_audited=0, total=total, **home)
    return SaleDocs(dl, line, inv, inv_line)


def _start(run: _Run, plan: SalePlan) -> Chain:
    return Chain(run, [stock_watch(plan.parts[5], plan.parts[4]), ledger_watch("AR", plan.parts[0])])


def _home_plan(run: _Run) -> SalePlan:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable(_NO_STOCK)
    return SalePlan(parts, _PRICE, tax_rate(run.env.bag), run.cell(invoice_type_sql(parts[0])) or _ORDINARY)


# ---- 本位币 ----


def _domestic(run: _Run) -> tuple[str, str]:
    plan = _home_plan(run)
    party = plan.party()
    fund = ready(run, "AR", party.money, plan.tax != 0)
    chain = _start(run, plan)
    docs = sale_docs(chain, plan)
    bill = audit(chain, party, "inv", ("sale_invoice", docs.invoice, docs.invoice_line))
    pz = voucher(chain, party, [bill])
    paid = pay(chain, party, fund, [bill])
    number = writeoff(chain, party, paid, [bill])
    return "PASS", f"发票 {docs.invoice}：制单 {pz}、收款 {paid.doc}、核销 {number}" + chain.unwind()


# ---- 外币 ----


def _bill(chain: Chain, party: Party, pick: avb.Pick) -> Bill:
    """外币应收单（运保费）：两行本币对方科目。"""
    run = chain.run
    body = avb.bill_body(pick, run.env.today)

    def act() -> int:
        doc = run.made(CREATE, body, "新增应收单")
        run.drop("ar_bill", doc)
        return verified(run, "ar_bill", doc, "应收单")

    fc = avb.FREIGHT
    home = party.money.home(fc)
    doc = chain.stage("应收单", act, {"ledger.bills": 1, "ledger.docs": 1, "ledger.balance": home, "ledger.balance_fc": fc})
    return watch_bill(chain, party, Bill("bill", "ar_bill", doc, doc_no(run, "ar_bill", doc), fc, home))


def _foreign_plan(run: _Run, taxed: bool) -> tuple[SalePlan, avb.Pick]:
    found = run.pick(avb_sql.pick_sql(int(run.env.today[:4])), avb_sql.PICK_WIDTH)
    if found is None:
        raise _NotApplicable("账套挑不到外币销售发票，或没有同币种、两行本币对方科目的手工应收单")
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable(_NO_STOCK)
    pick = avb.Pick(*found)._replace(dept=parts[2], person=parts[3])
    tax = tax_rate(run.env.bag) if taxed else 0
    if taxed and tax == 0:
        raise _NotApplicable("账套缺省税率是 0，同 chain-sale-foreign")
    vouch_type = (run.cell(invoice_type_sql(pick.cus)) if taxed else "") or _ORDINARY
    total = Decimal(_FX_PRICE * QTY) - avb.FREIGHT
    money = Money(pick.cur, Decimal(pick.rate))
    return SalePlan([pick.cus, *parts[1:]], _FX_PRICE, tax, vouch_type, money, total), pick


def _foreign(run: _Run, taxed: bool) -> tuple[str, str]:
    plan, pick = _foreign_plan(run, taxed)
    party = plan.party()
    fund = ready(run, "AR", party.money, taxed)
    chain = _start(run, plan)
    docs = sale_docs(chain, plan)
    bills = [audit(chain, party, "inv", ("sale_invoice", docs.invoice, docs.invoice_line)), _bill(chain, party, pick)]
    pz = voucher(chain, party, bills)
    paid = pay(chain, party, fund, bills)
    number = writeoff(chain, party, paid, bills)
    note = f"{plan.money.cur} 税率 {plan.tax}：发票 {docs.invoice} + 应收单 {bills[1].doc} 合并制单 {pz}、收款 {paid.doc}、核销 {number}"
    return "PASS", note + chain.unwind()


# ---- 退货 ----


def _return_docs(chain: Chain, docs: SaleDocs) -> tuple[int, int]:
    """退 1 个：退货单 → 红字销售出库单 → 红字销售发票，都审核（复核）；返回红字发票（主键, 行主键）。"""
    run = chain.run

    def back() -> int:
        body = {"type": "sale_return", "id": docs.dispatch, "head": {"invoiced": True},
                "lines": [{"source_line_id": int(docs.line), "quantity": 1}]}
        doc = run.made(GEN, body, "参照发货单生成退货单")
        run.drop("sale_return", doc)
        return verified(run, "sale_return", doc, "退货单")

    ret = chain.stage("退货单", back, {"so.shipped": -1, "so.returned": 1, "dl.returned": 1, "dl.returned_billed": 1})
    line = run.cell(disp_line_sql(str(ret)))
    chain.add(dispatch_watch("ret", line), qty=-1, audited=1, out=0, invoiced=0)
    ask = {"id": ret, "source_type": "sale_return", "lines": [{"source_line_id": int(line), "quantity": 1}]}

    def red_out() -> int:
        doc = _doc_id(run.ok(GEN, {"type": "sale_out", **ask}, "生成红字销售出库单"))
        run.drop("sale_out", doc)
        return verified(run, "sale_out", doc, "红字销售出库单")

    out = chain.stage("红字销售出库单", red_out, {"ret.out": -1, "stock.qty": 1})
    chain.add(out_watch("red_out", out), qty=-1, audited=1, invoiced=0)
    red = chain.stage("红字销售发票", lambda: _invoice(run, {"type": "sale_invoice", **ask}, "红字销售发票"),
                      {"so.invoiced": -1, "ret.invoiced": -1, "red_out.invoiced": -1})
    chain.add(sale_invoice_watch("red", red[0]), qty=-1, audited=1, ar_audited=0, total=-_PRICE, home=-_PRICE)
    return red


def _returned(run: _Run) -> tuple[str, str]:
    plan = _home_plan(run)
    party = plan.party()
    ready(run, "AR", party.money, plan.tax != 0)
    chain = _start(run, plan)
    docs = sale_docs(chain, plan)
    blue = audit(chain, party, "inv", ("sale_invoice", docs.invoice, docs.invoice_line))
    red = audit(chain, party, "red", ("sale_invoice", *_return_docs(chain, docs)))
    number = red_offset(chain, party, red, blue)
    return "PASS", f"蓝字发票 {blue.doc}、红字发票 {red.doc}（-1）：红票对冲 {number}" + chain.unwind()


# ---- 登记 ----


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return op


CHAIN_SALE_OPS = {
    "chain_sale_domestic": _op(_domestic),
    "chain_sale_foreign": _op(lambda run: _foreign(run, False)),
    "chain_sale_foreign_taxed": _op(lambda run: _foreign(run, True)),
    "chain_sale_return": _op(_returned),
}
_AR_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice", "period:close"))
_MONEY_TAGS = _AR_TAGS | frozenset(("new:ar_receipt", "w:ar_receipt", "gl", "new:gl:转"))
_BASE = (CREATE, VERIFY, GEN, DELETE)
_MONEY = (VOUCHER, DROP, WRITEOFF, UNDO_WRITEOFF)
_FX_TEXT = "销售订单到核销整条链（外币、{}）：发票价低于订单价，差额立应收单，两张合并制单、收款、核销，再逐步退回到原值"
_CASES = (
    ("chain-sale-domestic", "销售订单 → 发货 → 出库 → 开票 → 应收审核 → 制单 → 收款 → 核销整条链：每步核对累计列和往来，再逐步退回到原值",
     _MONEY_TAGS, _BASE + _MONEY),
    ("chain-sale-foreign", _FX_TEXT.format("税率 0"), _MONEY_TAGS | {"new:ar_bill", "w:ar_bill"}, _BASE + _MONEY),
    ("chain-sale-foreign-taxed", _FX_TEXT.format("账套缺省税率"), _MONEY_TAGS | {"new:ar_bill", "w:ar_bill"}, _BASE + _MONEY),
    ("chain-sale-return", "销售退货整条链：开票并应收审核后退货 → 红字出库 → 红字发票 → 应收审核 → 红票对冲，再逐步退回到原值",
     _AR_TAGS | {"w:sale_return"}, _BASE + (RED_OFFSET, UNDO_PROCESS)),
)


def chain_sale_cases() -> list[CaseSpec]:
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True, optional=True,
                 tags=frozenset(tags), routes=routes)
        for name, title, tags, routes in _CASES
    ]
