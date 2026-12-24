"""采购一侧和购销一体的整条业务链：每条用例自建单据，在同一批单据上走完全程，每步核对落库的行和上游累计列，再逐步退回。

chain-purchase-pay：采购订单 2 个 → 到货单（账套用到货单时）→ 采购入库单（审核）→ 采购发票（复核）→ 结算 → 应付审核 → 制单 →
  付款单 → 付款单制单（正式写入 ap_payment 凭证）→ 核销，再倒序退回。结算月以前采购未结账时 N/A（U8 不许结算）。
chain-buy-sell：同一存货、同一数量先买后卖：采购订单 → 采购入库单 → 销售订单 → 发货单 → 销售出库单 → 销售发票，
  再由采购入库开采购发票 → 应付审核 → 制单，倒序退回。存货既能外购又能销售，不要求有结存。
chain-purchase-return：订单到应付审核（不结算）后退 1 个：采购退货单 → 红字采购入库 → 红字采购发票 → 应付审核 → 与蓝字发票
  红票对冲，倒序退回。

账套条件在第一次写入之前核对，不满足记 N/A（见 chain_arap.ready）。销售一侧的步骤和蓝字销售发票的例外见 chain_sale、chain_base。
步骤 kind 为 "custom"，sql_name 是操作名（CHAIN_PURCHASE_OPS 并入 ops_run）；SQL 在 chain_sql。
"""

from __future__ import annotations

from typing import NamedTuple

from co.e2e.account_values import tax_rate
from co.e2e.casespec import pu_settle_manual as sm
from co.e2e.casespec import pu_settle_manual_sql as sm_sql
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
    pay,
    ready,
    red_offset,
    voucher,
    writeoff,
)
from co.e2e.casespec.chain_base import ANY, DELETE, Chain
from co.e2e.casespec.chain_sale import GEN, QTY, SalePlan, _op, sale_docs
from co.e2e.casespec.chain_sql import (
    READY_COLS,
    arrival_watch,
    buy_sell_pick_sql,
    has_arrival_sql,
    invoice_type_sql,
    ledger_watch,
    po_watch,
    purchase_in_watch,
    purchase_invoice_watch,
    ready_sql,
    stock_watch,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_arrival_in import _seed
from co.e2e.casespec.stock_plus import _SALE_TAGS, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import havepo_sql

_PRICE = 100
_BUY_SELL_COLS = 9


class Source(NamedTuple):
    """采购入库的来源：单据类型、主键、行主键，以及入库时来源行上动的列。"""

    kind: str
    doc: int
    line: int
    column: str


def _party(seed: sm._Seed) -> Party:
    return Party("AP", seed.ven, seed.dep, "", Money())


def _start(run: _Run, seed: sm._Seed) -> Chain:
    return Chain(run, [stock_watch(seed.wh, seed.inv), ledger_watch("AP", seed.ven)])


# ---- 各步 ----


def _order(chain: Chain, seed: sm._Seed) -> Source:
    po, line = chain.stage("采购订单", lambda: sm._order(chain.run, seed, QTY))
    chain.add(po_watch(line), qty=QTY, audited=1, arrived=0, received=0, invoiced=0, returned=0)
    return Source("purchase_order", po, line, "po.received")


def _arrive(chain: Chain, seed: sm._Seed, order: Source) -> Source:
    run = chain.run
    body = sm._gen_body("arrival", order.doc, order.line, QTY, {"cWhCode": seed.wh})
    arr = chain.stage("到货单", lambda: sm._made_verified(run, GEN, body, "参照采购订单生成到货单"), {"po.arrived": QTY})
    line = sm._line_id(run.cell(sm_sql.arrival_line_sql(arr)), "到货单行")
    chain.add(arrival_watch("arr", line), qty=QTY, audited=1, stocked=0, returned=0)
    return Source("arrival", arr, line, "arr.stocked")


def _receive(chain: Chain, seed: sm._Seed, source: Source) -> tuple[int, int]:
    """采购入库单并审核；返回（主键, 行主键）。经到货单入库时订单行的累计入库一并增加。"""
    run = chain.run
    body = dict(sm._gen_body("purchase_in", source.doc, source.line, QTY, {"cWhCode": seed.wh}), source_type=source.kind)
    moves = {"po.received": QTY, source.column: QTY, "stock.qty": QTY}
    pin = chain.stage("采购入库单", lambda: sm._verified_in(run, body, "生成采购入库单"), moves)
    line = sm._line_id(run.cell(sm_sql.rd_line_sql(pin)), "入库行")
    chain.add(purchase_in_watch("rd", line), qty=QTY, audited=1, invoiced=0, settled=0)
    return pin, line


def _bill(chain: Chain, party: Party, received: tuple[int, int], settle: bool = False) -> Bill:
    """采购发票（复核）→ 结算（可选）→ 应付审核。应付审核之后 U8 不再许结算，所以结算在前。"""
    run = chain.run
    pbv, line = chain.stage("采购发票", lambda: sm._invoice_doc(run, *received, QTY), {"rd.invoiced": QTY, "po.invoiced": QTY})
    chain.add(purchase_invoice_watch("bill", line), qty=QTY, audited=1, ap_audited=0, settled=0, dated=0)
    if settle:
        pair = {"in_line_id": received[1], "invoice_line_id": line, "quantity": QTY}
        chain.stage("采购结算", lambda: sm._settle(run, [pair]), {"rd.settled": QTY, "bill.settled": QTY, "bill.dated": 1})
    return audit(chain, party, "bill", ("purchase_invoice", pbv, line))


# ---- 采购到付款 ----


def _purchase_pay(run: _Run) -> tuple[str, str]:
    seed = sm._seed(run)
    party = _party(seed)
    fund = ready(run, "AP", party.money, tax_rate(run.env.bag) != 0)
    arrives = run.cell(has_arrival_sql()) == "1"
    chain = _start(run, seed)
    source = _order(chain, seed)
    if arrives:
        source = _arrive(chain, seed, source)
    bill = _bill(chain, party, _receive(chain, seed, source), settle=True)
    pz = voucher(chain, party, [bill])
    paid = pay(chain, party, fund, [bill])
    paid_pz = voucher(chain, party, [paid], fund.cash)
    number = writeoff(chain, party, paid, [bill])
    way = "经到货单" if arrives else "不经到货单"
    note = f"{way}，发票 {bill.doc} 制单 {pz}，付款单 {paid.doc} 制单 {paid_pz}，核销 {number}"
    return "PASS", note + chain.unwind()


# ---- 先买后卖 ----


def _buy_sell(run: _Run) -> tuple[str, str]:
    parts = run.pick(buy_sell_pick_sql(), _BUY_SELL_COLS)
    if parts is None:
        raise _NotApplicable("账套挑不到既能外购又能销售、不管批次和检验的存货，或没有采购入库、销售订单可取档案")
    seed = sm._Seed(parts[:5], run.cell(havepo_sql()) == "1")
    party = _party(seed)
    tax = tax_rate(run.env.bag)
    ready(run, "AP", party.money, tax != 0)
    if (run.pick(ready_sql("AR", run.env.today), READY_COLS) or [""])[0] != "0":
        raise _NotApplicable("账套本月销售、库存、应收或总账已结账")
    plan = SalePlan([*parts[5:], seed.inv, seed.wh], _PRICE, tax, run.cell(invoice_type_sql(parts[5])) or "27")
    chain = _start(run, seed)
    received = _receive(chain, seed, _order(chain, seed))
    sold = sale_docs(chain, plan)
    bill = _bill(chain, party, received)
    pz = voucher(chain, party, [bill])
    return "PASS", f"存货 {seed.inv}：入库 {received[0]}、销售发票 {sold.invoice}、采购发票 {bill.doc} 制单 {pz}" + chain.unwind()


# ---- 退货 ----


def _return_bill(chain: Chain, party: Party, seed: sm._Seed, source: Source) -> Bill:
    """退 1 个：采购退货单 → 红字采购入库 → 红字采购发票 → 应付审核。"""
    run = chain.run
    head = {"cWhCode": seed.wh, "dDate": run.env.today}
    ask = dict(sm._gen_body("purchase_return", source.doc, source.line, 1, head), source_type="arrival")
    ret = chain.stage("采购退货单", lambda: sm._made_verified(run, GEN, ask, "参照到货单生成采购退货单"),
                      {"arr.returned": 1, "po.returned": 1, "po.arrived": -1})
    ret_line = sm._line_id(run.cell(sm_sql.arrival_line_sql(ret)), "退货单行")
    chain.add(arrival_watch("ret", ret_line), qty=-1, audited=1, stocked=0)
    body = dict(sm._gen_body("purchase_in", ret, ret_line, 1, head), source_type="purchase_return")
    # 红字入库是否减订单行的累计入库没有实测，只核对撤回后复原。
    pin = chain.stage("红字采购入库单", lambda: sm._verified_in(run, body, "参照采购退货单生成红字采购入库单"),
                      {"ret.stocked": -1, "stock.qty": -1, "po.received": ANY})
    line = sm._line_id(run.cell(sm_sql.rd_line_sql(pin)), "红字入库行")
    chain.add(purchase_in_watch("red_rd", line), qty=-1, audited=1, invoiced=0)
    pbv, bill_line = chain.stage("红字采购发票", lambda: sm._invoice_doc(run, pin, line, 1),
                                 {"red_rd.invoiced": -1, "po.invoiced": -1})
    chain.add(purchase_invoice_watch("red", bill_line), qty=-1, audited=1, ap_audited=0)
    return audit(chain, party, "red", ("purchase_invoice", pbv, bill_line))


def _purchase_return(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    party = _party(seed)
    ready(run, "AP", party.money, tax_rate(run.env.bag) != 0)
    chain = _start(run, seed)
    source = _arrive(chain, seed, _order(chain, seed))
    blue = _bill(chain, party, _receive(chain, seed, source))
    red = _return_bill(chain, party, seed, source)
    number = red_offset(chain, party, red, blue)
    return "PASS", f"蓝字发票 {blue.doc}、红字发票 {red.doc}（-1）：红票对冲 {number}" + chain.unwind()


# ---- 登记 ----


CHAIN_PURCHASE_OPS = {
    "chain_purchase_pay": _op(_purchase_pay),
    "chain_buy_sell": _op(_buy_sell),
    "chain_purchase_return": _op(_purchase_return),
}
_PU_TAGS = frozenset(("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival", "new:purchase_in", "w:purchase_in",
                      "new:purchase_invoice", "w:purchase_invoice", "stock", "period:close", "opening:pu"))
_GL_TAGS = frozenset(("gl", "new:gl:转"))
_BASE = (CREATE, GEN, VERIFY, DELETE)
_CASES = (
    ("chain-purchase-pay",
     "采购订单 → 到货 → 入库 → 开票 → 结算 → 应付审核 → 制单 → 付款 → 付款制单 → 核销整条链：每步核对累计列和往来，再逐步退回到原值",
     _PU_TAGS | _GL_TAGS | {"new:purchase_settle", "w:purchase_settle", "new:ap_payment", "w:ap_payment", "new:gl:付"},
     _BASE + (VOUCHER, DROP, WRITEOFF, UNDO_WRITEOFF)),
    ("chain-buy-sell", "同一存货先买后卖整条链：采购入库供货给销售出库，销售开票后采购开票、应付审核、制单，再逐步退回到原值",
     _PU_TAGS | _GL_TAGS | _SALE_TAGS | {"new:sale_invoice", "w:sale_invoice"}, _BASE + (VOUCHER, DROP)),
    ("chain-purchase-return", "采购退货整条链：开票并应付审核后退货 → 红字入库 → 红字发票 → 应付审核 → 红票对冲，再逐步退回到原值",
     _PU_TAGS | {"new:purchase_return", "w:purchase_return"}, _BASE + (RED_OFFSET, UNDO_PROCESS)),
)


def chain_purchase_cases() -> list[CaseSpec]:
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True, optional=True,
                 tags=frozenset(tags), routes=routes)
        for name, title, tags, routes in _CASES
    ]
