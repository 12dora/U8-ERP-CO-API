"""保质期存货的到货单、采购订单生成采购入库时由请求给批号和日期（并在 shelf-po-add-made）。"""

from __future__ import annotations

from co.e2e.account_values import home_currency, tax_rate
from co.e2e.casespec import shelf_docs
from co.e2e.casespec.made_inv import Made
from co.e2e.casespec.pu_aux import _gen
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.shelf_out_sql import line_rows_sql
from co.e2e.casespec.shelf_stock import CREATE, LOT, MEMO, SHELF_DAYS, verify
from co.e2e.casespec.stock_plus import _Fail, _Run
from co.e2e.casespec.stock_plus_sql import po_line_sql


def _ordered(run: _Run, base: shelf_docs._Po) -> tuple[int, int]:
    """已审核的采购订单（保质期存货 4 件）及其行。"""
    head = {"cvencode": base.ven, "cdepcode": base.dep, "cptcode": base.ptype, "dpodate": run.env.today, "cmemo": MEMO,
            "cexch_name": home_currency(run.env.bag), "nflat": 1}
    lines = [{"cinvcode": base.item.inv, "iquantity": 4, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}]
    po = run.made(CREATE, {"type": "purchase_order", "head": head, "lines": lines}, "新建采购订单")
    run.drop("purchase_order", po)
    verify(run, "purchase_order", po)
    return po, int(run.cell(po_line_sql(str(po))))


def _received_line(run: _Run, base: shelf_docs._Po, doc: int, what: str) -> None:
    """入库行的批号、日期取请求，保质期和单位取存货档案。"""
    item = base.item
    rows = [row.split("|")[:5] for row in run.cells(line_rows_sql("purchase_in", doc, item.inv))]
    want = [LOT, item.made, item.valid, str(SHELF_DAYS["imassdate"]), "3"]
    if rows != [want]:
        raise _Fail(f"{what}：入库行应为 {want}，实际 {rows}"[:240])


def received(run: _Run, made: Made) -> str:
    """到货单、采购订单没有批号和日期时，生成采购入库由请求给出。"""
    base = shelf_docs._Po(run, made)
    item = base.item
    lot = {"cbatch": LOT, "dmadedate": item.made, "dvdate": item.valid}
    po, po_line = _ordered(run, base)
    arr = _gen(run, "arrival", ("purchase_order", po, po_line), 4, base.wh)
    verify(run, "arrival", arr)
    stored = _gen(run, "purchase_in", ("arrival", arr, int(run.cell(arrival_line_sql(arr)))), 4, base.wh, **lot)
    _received_line(run, base, stored, "参照到货单")
    verify(run, "purchase_in", stored)
    run.settle(1)
    po, po_line = _ordered(run, base)
    direct = _gen(run, "purchase_in", ("purchase_order", po, po_line), 4, base.wh, **lot)
    _received_line(run, base, direct, "参照采购订单")
    verify(run, "purchase_in", direct)
    run.settle(1)
    return f"到货单、采购订单生成入库 {stored}、{direct} 由请求给批号和日期"
