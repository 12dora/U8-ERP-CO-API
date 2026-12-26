"""保质期存货的退货红字入库加行换批号（并在 shelf-po-add-made）与期初结存缺省保质期（shelf-opening-made）。"""

from __future__ import annotations

from co.e2e.account_values import home_currency, tax_rate
from co.e2e.casespec import shelf_docs
from co.e2e.casespec.made_inv import Made
from co.e2e.casespec.pu_aux import _gen
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.shelf_out_sql import line_rows_sql, stock_rows_sql
from co.e2e.casespec.shelf_stock import (
    CREATE, LOT, LOT2, MEMO, SHELF_DAYS, UPDATE, lines_match, lot_dates, same_lots, span, verify,
)
from co.e2e.casespec.stock_opening import stock_state
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import po_line_sql
from co.e2e.casespec.tier2 import tier2_refused

_OPENING = "stock_opening"


def _returned(run: _Run, made: Made) -> str:
    """参照采购退货单的红字入库修改时新增退货行并指定另一批号：行上日期取该批号结存，两个批号结存的日期不变。"""
    base = shelf_docs._Po(run, made)
    item = base.item
    made2, valid2 = span(run.env.today, 1)
    lots = (item.lot(), {"cbatch": LOT2, "dmadedate": made2, "dvdate": valid2, **SHELF_DAYS})
    item.stock_in(base.wh, [{"cinvcode": item.inv, "iquantity": 3, "iunitcost": 1, **lot} for lot in lots])
    rate = tax_rate(run.env.bag)
    head = {"cvencode": base.ven, "cdepcode": base.dep, "cptcode": base.ptype, "dpodate": run.env.today, "cmemo": MEMO,
            "cexch_name": home_currency(run.env.bag), "nflat": 1}
    lines = [{"cinvcode": item.inv, "iquantity": 4, "iunitprice": 10, "ipertaxrate": rate}]
    po = run.made(CREATE, {"type": "purchase_order", "head": head, "lines": lines}, "新建采购订单")
    run.drop("purchase_order", po)
    verify(run, "purchase_order", po)
    po_line = int(run.cell(po_line_sql(str(po))))
    # 退货单参照采购订单：订单行要有到货数，到货单不必入库。
    verify(run, "arrival", _gen(run, "arrival", ("purchase_order", po, po_line), 4, base.wh))
    back = _gen(run, "purchase_return", ("purchase_order", po, po_line), 2, base.wh)
    verify(run, "purchase_return", back)
    back_line = int(run.cell(arrival_line_sql(back)))
    red = _gen(run, "purchase_in", ("purchase_return", back, back_line), 1, base.wh, cbatch=LOT)
    before = lot_dates(item)
    add = {"op": "add", "source_line_id": back_line, "iquantity": 1, "cbatch": LOT2}
    run.ok(UPDATE, {"type": "purchase_in", "id": red, "lines": [add]}, "红字入库新增退货行")
    lines_match(item, "purchase_in", red, before, "新增退货行")
    batches = sorted(row.split("|")[0] for row in run.cells(line_rows_sql("purchase_in", red, item.inv)))
    if batches != [LOT, LOT2]:
        raise _Fail(f"红字入库应有两个批号的行，实际 {batches}")
    same_lots(item, before, "新增退货行后")
    verify(run, "purchase_in", red)
    same_lots(item, before, "审核后")
    run.settle(1)
    return f"红字入库 {red} 新增退货行换批号 {LOT2}，日期取该批号结存"


def po_add(run: _Run, made: Made) -> tuple[str, str]:
    status, note = shelf_docs.po_add(run, made)
    if status != "PASS":
        return status, note
    return status, note + "；" + _returned(run, made)


def _opening_rows(run: _Run, doc: int, inv: str) -> list[str]:
    rows = run.cells(line_rows_sql(_OPENING, doc, inv))
    if not rows:
        raise _Fail(f"回读不到期初结存单 {doc}")
    for row in rows:
        # 批号|生产日期|失效日期|保质期|单位|…
        if row.split("|")[3:5] != [str(SHELF_DAYS["imassdate"]), "3"]:
            raise _Fail(f"期初结存单行没有取存货档案的保质期和单位：{row}"[:240])
    return rows


def opening(run: _Run, made: Made) -> tuple[str, str]:
    """期初结存单新增与修改新增行不给保质期和单位：单据行、现存量取存货档案。"""
    start, closed, posted, _count = stock_state(run.env, run.spec)
    if not start or closed == "1" or posted == "1":
        raise _NotApplicable("库存期初不能录入（库存未启用、首月已月结或存货核算已期初记账）")
    base = shelf_docs._Po(run, made)
    item = base.item
    line = {"cinvcode": item.inv, "iquantity": 2, "iunitcost": 1, "cbatch": LOT, "dmadedate": item.made, "dvdate": item.valid}
    status, payload = run.send(CREATE, {"type": _OPENING, "head": {"cwhcode": base.wh}, "lines": [line]})
    if tier2_refused(status, payload):
        raise _NotApplicable("桥没有对本账套开放期初结存单写入")
    if status != 200:
        raise _Fail(f"新增期初结存单：{status} {payload.get('code')} {payload.get('message')}"[:240])
    doc = int(payload["id"])
    run.drop(_OPENING, doc)
    _opening_rows(run, doc, item.inv)
    made2, valid2 = span(run.env.today, 1)
    add = {"op": "add", **line, "cwhcode": base.wh, "cbatch": LOT2, "dmadedate": made2, "dvdate": valid2}
    run.ok(UPDATE, {"type": _OPENING, "id": doc, "lines": [add]}, "期初结存单新增行")
    _opening_rows(run, doc, item.inv)
    # 库存选项「审核时改现存量」打开的账套，审核之后才有现存量。
    verify(run, _OPENING, doc)
    stock = run.cells(stock_rows_sql(item.inv))
    if len(stock) != 2 or any(row.split("|")[4:6] != [str(SHELF_DAYS["imassdate"]), "3"] for row in stock):
        raise _Fail(f"现存量应有两个批号、保质期取存货档案 {stock}"[:240])
    run.settle(2)
    return "PASS", f"自建存货 {item.inv}：期初结存单 {doc} 新增和加行都按存货档案写保质期"
