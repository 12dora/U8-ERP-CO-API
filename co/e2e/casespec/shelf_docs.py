"""shelf_out 各用例的单据步骤。"""

from __future__ import annotations

from co.e2e.account_values import home_fields, tax_rate
from co.e2e.casespec.made_inv import Made
from co.e2e.casespec.made_inv_sql import shelf_made_pick_sql
from co.e2e.casespec.position_adjust_sql import pick_sql as bins_pick_sql
from co.e2e.casespec.purchase_sourced_edit_sql import po_two_lines_sql
from co.e2e.casespec.shelf_out_sql import line_id_sql, line_rows_sql, other_wh_sql
from co.e2e.casespec.shelf_stock import (
    CREATE, LOT, LOT2, MEMO, SHELF_DAYS, UPDATE, Item, checked, cycle, lines_match, lot_dates, same_lots, span, verify,
)
from co.e2e.casespec.stock_more import _with_havepo
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run, _dispatch, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import batch_sql, safe_lot


class _Base:
    """无来源单据的挑单：仓库、模板存货、供应商、部门、采购类型。"""

    def __init__(self, run: _Run, made: Made) -> None:
        parts = run.pick(shelf_made_pick_sql(), 5)
        if parts is None:
            raise _NotApplicable("账套挑不到不管货位的仓库和可作模板的外购简单存货")
        self.wh, self.template, self.ven, self.dep, self.ptype = (safe_lot(part) for part in parts)
        self.run = run
        self.item = Item(run, made, self.template)
        self.item.stock_in(self.wh, [
            {"cinvcode": self.item.inv, "iquantity": 10, "iunitcost": 1, **self.item.lot()},
            {"cinvcode": self.template, "iquantity": 5, "iunitcost": 1},
        ])

    def head(self, **more: object) -> dict:
        return {"ddate": self.run.env.today, "cwhcode": self.wh, "cmemo": MEMO, **more}

    def out_head(self, **more: object) -> dict:
        return self.head(crdcode=self.item.rd_out, cdepcode=self.dep, **more)

    def line(self, qty: int = 1, **more: object) -> dict:
        return {"cinvcode": self.item.inv, "iquantity": qty, "cbatch": LOT, **more}

    def body(self, kind: str, head: dict, **line: object) -> dict:
        return {"type": kind, "head": head, "lines": [self.line(**line)]}


def _optional(base: _Base, kind: str, body: dict, what: str) -> str:
    """账套选项不允许无来源录入（409）时跳过，返回说明；否则走一整轮。"""
    status, payload = base.run.send(CREATE, body)
    if status == 409 and "账套" in str(payload.get("message") or ""):
        return f"{what}跳过（{str(payload.get('message'))[:30]}）"
    if status != 200:
        raise _Fail(f"{what}：{status} {payload.get('code')} {payload.get('message')}"[:240])
    doc = int(payload["id"])
    base.run.drop(kind, doc)
    checked(base.item, kind, doc, lot_dates(base.item), what)
    base.run.settle(1)
    return ""


def _red_purchase(base: _Base) -> dict:
    head = base.head(cvencode=base.ven, cdepcode=base.dep, cptcode=base.ptype, red=True)
    return base.body("purchase_in", head, iunitcost=1, itaxrate=tax_rate(base.run.env.bag))


def _swap_and_add(base: _Base, kind: str) -> str:
    """普通存货的出库单：修改里原行换入保质期存货并新增行。账套不允许无来源录入时返回说明。"""
    run, item = base.run, base.item
    body = {"type": kind, "head": base.out_head(), "lines": [{"cinvcode": base.template, "iquantity": 1}]}
    status, payload = run.send(CREATE, body)
    if status == 409 and "账套" in str(payload.get("message") or ""):
        return f"{kind} 换存货跳过"
    if status != 200:
        raise _Fail(f"新建普通存货的 {kind}：{status} {payload.get('message')}"[:240])
    doc = int(payload["id"])
    run.drop(kind, doc)
    want = lot_dates(item)
    line = int(run.cell(line_id_sql(kind, doc)) or 0)
    lines = [{"op": "update", "line_id": line, "cinvcode": item.inv, "cbatch": LOT},
             {"op": "add", "cinvcode": item.inv, "iquantity": 1, "cbatch": LOT}]
    run.ok(UPDATE, {"type": kind, "id": doc, "lines": lines}, f"{kind} 换入保质期存货并新增行")
    checked(item, kind, doc, want, f"修改后的 {kind}")
    run.settle(1)
    return ""


def _red_add(base: _Base) -> None:
    """红字采购入库修改里新增保质期存货行。"""
    run, item = base.run, base.item
    want = lot_dates(item)
    doc = run.made(CREATE, _red_purchase(base), "新建红字采购入库")
    run.drop("purchase_in", doc)
    add = {"op": "add", **base.line(), "iunitcost": 1, "itaxrate": tax_rate(run.env.bag)}
    run.ok(UPDATE, {"type": "purchase_in", "id": doc, "lines": [add]}, "红字采购入库新增行")
    checked(item, "purchase_in", doc, want, "红字采购入库新增行")
    run.settle(1)


def _transfer(base: _Base) -> str:
    """调拨单不给日期，按转出仓结存带。"""
    run, item = base.run, base.item
    into = run.cell(other_wh_sql(base.wh))
    if not into:
        return "调拨跳过（没有第二个不管货位的仓库）"
    head = {"dtvdate": run.env.today, "cowhcode": base.wh, "ciwhcode": safe_lot(into), "cordcode": item.rd_out,
            "cirdcode": item.rd_in, "codepcode": base.dep, "cidepcode": base.dep, "cmemo": MEMO}
    want = lot_dates(item)
    line = {"cinvcode": item.inv, "itvquantity": 1, "cbatch": LOT}
    doc = run.made(CREATE, {"type": "transfer", "head": head, "lines": [line]}, "新建调拨单")
    run.drop("transfer", doc)
    rows = run.cells(line_rows_sql("transfer", doc, item.inv))
    days = {"|".join(row.split("|")[:3]) for row in want}
    if not rows or not {"|".join(row.split("|")[:3]) for row in rows} <= days:
        raise _Fail(f"调拨行批次日期 {rows} 与结存 {sorted(want)} 不一致"[:240])
    verify(run, "transfer", doc)
    run.settle(1)
    return ""


def _change_lot(base: _Base) -> None:
    """再入另一个批号；修改出库行换批号，日期跟着换。"""
    run, item = base.run, base.item
    other = _dated(LOT2, run.env.today, 1)
    item.stock_in(base.wh, [{"cinvcode": item.inv, "iquantity": 3, "iunitcost": 1, **other, **SHELF_DAYS}])
    doc = run.made(CREATE, base.body("other_out", base.out_head()), "新建其他出库")
    run.drop("other_out", doc)
    line = int(run.cell(line_id_sql("other_out", doc)) or 0)
    want = lot_dates(item)
    change = [{"op": "update", "line_id": line, "cbatch": LOT2}]
    run.ok(UPDATE, {"type": "other_out", "id": doc, "lines": change}, "改批号")
    lines_match(item, "other_out", doc, _lot_of(item, LOT2), "改批号后")
    same_lots(item, want, "改批号后")
    run.settle(1)


def _change_wh(base: _Base) -> str:
    """另一仓库同批号是另一组日期、入库没给保质期天数：天数取档案；出库单只改表头仓库，行上日期跟着换。"""
    run, item = base.run, base.item
    other = run.cell(other_wh_sql(base.wh))
    if not other:
        return "换仓库跳过（没有第二个不管货位的仓库）"
    wh = safe_lot(other)
    item.stock_in(wh, [{"cinvcode": item.inv, "iquantity": 3, "iunitcost": 1, **_dated(LOT, run.env.today, 3)}])
    want = {"|".join(row.split("|")[1:9]) for row in item.records() if row.startswith(f"{wh}|{LOT}|")}
    if not want or any(dates.split("|")[3] != str(SHELF_DAYS["imassdate"]) for dates in want):
        raise _Fail(f"其他入库没给保质期天数，结存应取存货档案 {sorted(want)}"[:240])
    doc = run.made(CREATE, base.body("other_out", base.out_head()), "新建其他出库")
    run.drop("other_out", doc)
    run.ok(UPDATE, {"type": "other_out", "id": doc, "head": {"cwhcode": wh}}, "只改仓库")
    lines_match(item, "other_out", doc, want, "只改仓库后")
    run.settle(1)
    return ""


def _dated(lot: str, today: str, back: int) -> dict:
    made, valid = span(today, back)
    return {"cbatch": lot, "dmadedate": made, "dvdate": valid}


def _lot_of(item: Item, lot: str) -> set[str]:
    return {dates for dates in lot_dates(item) if dates.startswith(f"{lot}|")}


def _same_lot_again(base: _Base) -> str:
    """同一批号再入另一组日期：结存按批号只有一条记录，出库不给日期仍按它带；给结存里没有的日期 409。"""
    run, item = base.run, base.item
    again = _dated(LOT, run.env.today, 2)
    head = base.head(crdcode=item.rd_in)
    line = {"cinvcode": item.inv, "iquantity": 2, "iunitcost": 1, **again, **SHELF_DAYS}
    body = {"type": "other_in", "head": head, "lines": [line]}
    status, payload = run.send(CREATE, body)
    if status != 200:
        return f"同批号另一组日期 U8 不收：{str(payload.get('message'))[:60]}"
    run.drop("other_in", int(payload["id"]))
    verify(run, "other_in", int(payload["id"]))
    # 结存行去掉仓库段后只比本仓库（调拨单在转入仓另有同批号记录）。
    rows = [row.split("|", 1) for row in item.records()]
    kept = {"|".join(rest.split("|")[:8]) for wh, rest in rows if wh == base.wh and rest.startswith(f"{LOT}|")}
    if len(kept) != 1:
        raise _Fail(f"同批号应只有一条结存记录 {sorted(kept)}"[:240])
    cycle(item, "other_out", base.body("other_out", base.out_head()), "同批号再入库后的其他出库")
    stated = dict(zip(("dmadedate", "dvdate"), min(kept).split("|")[1:3]))
    cycle(item, "other_out", base.body("other_out", base.out_head(), **stated), "指明结存日期的其他出库")
    unknown = _dated(LOT, run.env.today, 5)
    status, payload = run.send(CREATE, base.body("other_out", base.out_head(), **unknown))
    if status != 409 or payload.get("field") != "lines.dmadedate":
        raise _Fail(f"结存里没有的日期应 409：{status} {payload.get('message')}"[:240])
    return f"同批号再入另一组日期后结存 {min(kept)}"


def out_docs(run: _Run, made: Made) -> tuple[str, str]:
    base = _Base(run, made)
    item = base.item
    notes = [
        _optional(base, "material_out", base.body("material_out", base.out_head(), qty=2), "材料出库"),
        _optional(base, "material_out", base.body("material_out", base.out_head(red=True)), "材料退料"),
    ]
    cycle(item, "other_out", base.body("other_out", base.out_head(), qty=2), "其他出库")
    cycle(item, "purchase_in", _red_purchase(base), "红字采购入库")
    _red_add(base)
    notes.append(_transfer(base))
    sale = base.head(ccuscode=item.customer, cdepcode=base.dep)
    notes.append(_optional(base, "sale_out", base.body("sale_out", sale), "无来源销售出库"))
    notes += [_swap_and_add(base, "other_out"), _swap_and_add(base, "material_out")]
    _change_lot(base)
    notes.append(_same_lot_again(base))
    notes.append(_change_wh(base))
    return "PASS", "；".join([f"自建存货 {item.inv}", *[note for note in notes if note]])


def position_adjust(run: _Run, made: Made) -> tuple[str, str]:
    parts = run.pick(bins_pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套没有可调整的货位结存")
    wh, template, src, dst = (safe_lot(part) for part in parts[:4])
    item = Item(run, made, template)
    item.binned = True
    item.stock_in(wh, [{"cinvcode": item.inv, "iquantity": 5, "iunitcost": 1, "cposition": src, **item.lot()}])
    out = {"ddate": run.env.today, "cwhcode": wh, "crdcode": item.rd_out, "cmemo": MEMO}
    line = {"cinvcode": item.inv, "iquantity": 1, "cbatch": LOT, "cposition": src}
    cycle(item, "other_out", {"type": "other_out", "head": out, "lines": [line]}, "货位其他出库")
    head = {"ddate": run.env.today, "cwhcode": wh, "cmemo": MEMO}
    row = {"cinvcode": item.inv, "iquantity": 2, "cbatch": LOT, "cbposcode": src, "caposcode": dst}
    before = item.held()
    base = lot_dates(item)
    doc = run.made(CREATE, {"type": "position_adjust", "head": head, "lines": [row]}, "新建货位调整单")
    run.drop("position_adjust", doc)
    add = [{"op": "add", **row, "iquantity": 1}]
    run.ok(UPDATE, {"type": "position_adjust", "id": doc, "lines": add}, "货位调整单新增行")
    checked(item, "position_adjust", doc, base, "货位调整")
    run.settle(1)
    if item.held() != before:
        raise _Fail(f"删除货位调整单后货位结存没有复原 {before} → {item.held()}"[:240])
    return "PASS", f"自建存货 {item.inv}：货位出库、货位调整 {doc} 按货位结存带日期"


def sale_generate(run: _Run, made: Made) -> tuple[str, str]:
    parts = run.pick(batch_sql(), 8)
    if parts is None:
        raise _NotApplicable("账套挑不到可销售的批次存货作模板")
    wh = safe_lot(parts[5])
    item = Item(run, made, safe_lot(parts[4]))
    lines = [{"cinvcode": item.inv, "iquantity": 5, "iunitcost": 1, **lot, **SHELF_DAYS}
             for lot in (item.lot(), _dated(LOT2, run.env.today, 1))]
    item.stock_in(wh, lines)
    so = _sale_order(run, [*parts[:4], item.inv], 2, home_fields(run.env.bag))
    dl, line = _dispatch(run, so, wh, 2, LOT)
    lines_match(item, "dispatch", dl, _lot_of(item, LOT), "发货单")
    before = item.held()
    base = lot_dates(item)
    out = _sale_out(run, dl, line, [(2, LOT2, "")])
    lines_match(item, "sale_out", out, _lot_of(item, LOT2), "销售出库")
    same_lots(item, base, "销售出库保存后")
    verify(run, "sale_out", out)
    same_lots(item, base, "销售出库审核后")
    run.settle(1)
    after = item.held()
    if _on_hand(after) != _on_hand(before):
        raise _Fail(f"删除销售出库单后结存没有复原 {before} → {after}"[:240])
    # 删掉换过批号的出库单后，发货单行仍是原批号，U8 把待发数量留在新批号上。
    kept = run.cells(line_rows_sql("dispatch", dl, item.inv))
    if not {"|".join(row.split("|")[:3]) for row in kept} <= {"|".join(row.split("|")[:3]) for row in base}:
        raise _Fail(f"发货单行的批次日期和结存对不上 {kept} {sorted(base)}"[:240])
    return "PASS", f"自建存货 {item.inv}：发货单按批号带日期，销售出库 {out} 换批号后日期取结存；删单后发货单行 {kept}，结存 {after}"


def _on_hand(rows: list[str]) -> tuple[list[str], float]:
    # 各批次的结存数量、待发数量合计（仓库|批号|生产|失效|数量|待入|待出）。
    return [row.rsplit("|", 2)[0] for row in rows], sum(float(row.rsplit("|", 1)[1] or 0) for row in rows)


def _po_body(run: _Run, made: Made) -> tuple[str, str]:
    base = _Po(run, made)
    item = base.item
    head = {"cvencode": base.ven, "cdepcode": base.dep, "cptcode": base.ptype, "dpodate": run.env.today, "cmemo": MEMO}
    price = {"iquantity": 2, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}
    lines = [{"cinvcode": base.template, **price}, {"cinvcode": item.inv, **price}]
    po = run.made(CREATE, {"type": "purchase_order", "head": head, "lines": lines}, "新建两行采购订单")
    run.drop("purchase_order", po)
    verify(run, "purchase_order", po)
    ids = run.pick(po_two_lines_sql(po), 2)
    if ids is None:
        raise _Fail(f"回读不到采购订单 {po} 的两行")
    first, second = int(ids[0]), int(ids[1])
    gen = {"type": "purchase_in", "id": po, "source_type": "purchase_order",
           "head": {"cWhCode": base.wh, "dDate": run.env.today},
           "lines": [{"source_line_id": first, "quantity": 1}]}
    doc = run.made("/v1/vouchers/generate", gen, "参照订单生成采购入库")
    run.drop("purchase_in", doc)
    add = {"op": "add", "source_line_id": second, "iquantity": 1, "cbatch": LOT}
    status, payload = run.send(UPDATE, {"type": "purchase_in", "id": doc, "lines": [add]})
    if status != 400:
        raise _Fail(f"缺生产、失效日期应 400：{status} {payload.get('message')}"[:240])
    add.update(dmadedate=item.made, dvdate=item.valid)
    run.ok(UPDATE, {"type": "purchase_in", "id": doc, "lines": [add]}, "新增保质期存货行")
    base_dates = lot_dates(item)
    if not any(dates.startswith(f"{LOT}|{item.made}|{item.valid}|30|3|") for dates in base_dates):
        raise _Fail(f"结存里没有新增行的批次日期和档案保质期 {sorted(base_dates)}"[:240])
    lines_match(item, "purchase_in", doc, base_dates, "新增行")
    verify(run, "purchase_in", doc)
    same_lots(item, base_dates, "审核后")
    return "PASS", f"采购订单 {po} 的入库单 {doc} 新增保质期存货行，日期照写、保质期取档案"


class _Po:
    def __init__(self, run: _Run, made: Made) -> None:
        parts = run.pick(shelf_made_pick_sql(), 5)
        if parts is None:
            raise _NotApplicable("账套挑不到不管货位的仓库和可作模板的外购简单存货")
        self.wh, self.template, self.ven, self.dep, self.ptype = (safe_lot(part) for part in parts)
        self.item = Item(run, made, self.template)


def po_add(run: _Run, made: Made) -> tuple[str, str]:
    return _with_havepo(run, lambda: _po_body(run, made))
