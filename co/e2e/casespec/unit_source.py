"""来源行的辅计量单位、换算率带到下游单据（unit_source）。计量单位组和存货由用例自建自删。

purchase-unit-fixed：固定换算、订单单位（采购默认单位）与库存默认单位不同。订单直接入库、订单到货再入库，
  生单、改数量、修改时新增来源行都带来源行单位。到货退货后参照采购退货单生成红字入库，带退货行单位。
purchase-unit-float：浮动换算。请购 10（件数 4）→ 订单 2（件数 0.8、换算率 2.5）→ 订单改数量、单位、件数
  → 采购入库部分生单、改数量、新增来源行。数量 1、件数 3000 的订单行全部入库，件数仍是 3000。
sale-unit-float：浮动换算。其他入库新增、修改 → 销售订单带单位和件数 → 部分发货、改数量 → 销售出库。
purchase-in-check-unit：订单用非库存默认单位，到货、来料检验后参照检验单入库，带检验单的单位。
product-in-check-unit：参照检验单位非库存默认单位的现有产品检验单入库（挑不到记 N/A）。
"""

from __future__ import annotations

from dataclasses import dataclass, replace
from datetime import date, datetime, timedelta
from decimal import Decimal

from co.e2e.account_values import home_fields, tax_rate
from co.e2e.casespec import unit_source_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rows
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_chain import order, source
from co.e2e.casespec.qm_merge import _fill
from co.e2e.casespec.qm_merge_reject import _approved, _head, arrive, inspected
from co.e2e.casespec.qm_reject import INCOMING
from co.e2e.casespec.qm_wf_cycles import _not_ready
from co.e2e.casespec.qm_write_sql import qmi_def_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_ARC = "/v1/archives/create"
_ARC_DELETE = "/v1/archives/delete"
_FIXED, _FLOAT = 1, 2


@dataclass(frozen=True)
class Base:
    wh: str
    ven: str
    dep: str
    ptype: str
    template: str


@dataclass(frozen=True)
class Item:
    """自建存货：main 主计量单位，aux 采购 / 销售默认单位，stock 库存默认单位。"""

    code: str
    main: str
    aux: str
    stock: str


def _base(run: _Run) -> Base:
    parts = run.pick(q.pick_base_sql(), 5)
    if parts is None:
        raise _NotApplicable("挑不到仓库、供应商、部门、采购类型和固定换算的模板存货")
    return Base(*(safe_lot(part) for part in parts))


def _archive(run: _Run, archive: str, code: str, fields: dict, extra: dict | None = None) -> None:
    run.ok(_ARC, {"archive": archive, "code": code, "fields": fields, **(extra or {})}, "新建档案 " + archive)
    run.undo.append((_ARC_DELETE, {"archive": archive, "code": code}, "删除档案 " + archive))


def _item(run: _Run, base: Base, group_type: int) -> Item:
    """固定换算组三个单位（1、5、8），浮动换算组两个单位（1、5）。"""
    tag = "E2U" + datetime.now().strftime("%H%M%S") + str(group_type)
    main, aux, stock = tag + "M", tag + "A", tag + "B" if group_type == _FIXED else tag + "A"
    _archive(run, "unit_group", tag, {"name": tag, "type": group_type})
    _archive(run, "unit", main, {"name": main, "group_code": tag})
    _archive(run, "unit", aux, {"name": aux, "group_code": tag, "changerate": 5})
    if stock != aux:
        _archive(run, "unit", stock, {"name": stock, "group_code": tag, "changerate": 8})
    fields = {"name": tag, "specs": tag, "unitgroup_code": tag, "main_measure": main, "puunit_code": aux,
              "saunit_code": aux, "stunit_code": stock, "caunit_code": aux, "cshopunit": main}
    _archive(run, "inventory", tag, fields, {"template": base.template})
    return Item(tag, main, aux, stock)


def _lines(run: _Run, kind: str, doc: int) -> list[list[str]]:
    return rows(run.env, run.spec, q.line_sql(kind, doc))


def _want(run: _Run, kind: str, doc: int, when: str, *want: tuple[str, object, object, object]) -> list[int]:
    """逐行核对（辅计量单位，换算率，件数，数量）；换算率 None 表示该表不查换算率。返回行主键。"""
    got = _lines(run, kind, doc)
    shown = f"{when}：{kind} 行 {[row[1:] for row in got]}，应为 {list(want)}"[:220]
    if len(got) != len(want):
        raise _Fail(shown)
    for row, (unit, rate, num, qty) in zip(got, want):
        numbers = [(row[3], num), (row[4], qty)] + ([] if rate is None else [(row[2], rate)])
        if row[1] != unit or any(abs(_dec(text) - Decimal(str(value))) > Decimal("0.00001") for text, value in numbers):
            raise _Fail(shown)
    return [int(row[0]) for row in got]


def _made(run: _Run, kind: str, request: dict, what: str) -> int:
    doc = run.made(_GEN if "id" in request else _CREATE, {"type": kind, **request}, what)
    run.drop(kind, doc)
    return doc


def _approve(run: _Run, kind: str, doc: int) -> None:
    run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核 " + kind)
    run.unverify(kind, doc)


def _edit(run: _Run, kind: str, doc: int, what: str, *ops: dict) -> None:
    run.ok(_UPDATE, {"type": kind, "id": doc, "lines": list(ops)}, what)


def _set(line: int, **cells: object) -> dict:
    return {"op": "update", "line_id": line, **cells}


def _add(source: int, qty: int) -> dict:
    return {"op": "add", "source_line_id": source, "iquantity": qty}


def _order(run: _Run, base: Base, item: Item) -> tuple[int, list[int]]:
    head = {"cvencode": base.ven, "cdepcode": base.dep, "cptcode": base.ptype, "dpodate": run.env.today}
    lines = [{"cinvcode": item.code, "iquantity": qty, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}
             for qty in (40, 16)]
    po = _made(run, "purchase_order", {"head": head, "lines": lines}, "新建两行采购订单")
    _approve(run, "purchase_order", po)
    ids = _want(run, "purchase_order", po, "订单缺省采购单位", (item.aux, None, 8, 40), (item.aux, None, 3.2, 16))
    return po, ids


def _receipts(run: _Run, base: Base, item: Item, ref: tuple[str, int], ids: list[int]) -> None:
    """参照来源单据 ref（订单或到货单）第一行入库 10 → 改 15 → 新增第二来源行 8。"""
    kind, source = ref
    request = {"id": source, "source_type": kind, "head": {"cWhCode": base.wh, "dDate": run.env.today},
               "lines": [{"source_line_id": ids[0], "quantity": 10}]}
    doc = _made(run, "purchase_in", request, f"参照 {kind} 生成采购入库单")
    line = _want(run, "purchase_in", doc, kind + " 生单", (item.aux, 5, 2, 10))[0]
    _edit(run, "purchase_in", doc, kind + " 入库单改数量", _set(line, iquantity=15))
    _want(run, "purchase_in", doc, kind + " 改数量", (item.aux, 5, 3, 15))
    _edit(run, "purchase_in", doc, kind + " 入库单新增来源行", _add(ids[1], 8))
    _want(run, "purchase_in", doc, kind + " 新增来源行", (item.aux, 5, 3, 15), (item.aux, 5, 1.6, 8))


def _fixed_body(run: _Run) -> tuple[str, str]:
    base = _base(run)
    item = _item(run, base, _FIXED)
    po, ids = _order(run, base, item)
    _receipts(run, base, item, ("purchase_order", po), ids)
    po, ids = _order(run, base, item)
    lines = [{"source_line_id": line, "quantity": qty} for line, qty in zip(ids, (40, 16))]
    request = {"id": po, "head": {"cWhCode": base.wh, "dDate": run.env.today}, "lines": lines}
    arrival = _made(run, "arrival", request, "订单生成到货单")
    _approve(run, "arrival", arrival)
    arrived = _want(run, "arrival", arrival, "到货单", (item.aux, 5, 8, 40), (item.aux, 5, 3.2, 16))
    _receipts(run, base, item, ("arrival", arrival), arrived)
    _return_receipt(run, base, item, arrival, arrived[0])
    return "PASS", "订单直接入库、到货入库的生单、改数量、新增来源行和退货红字入库都带订单单位和换算率 5（库存默认单位换算率 8）"


def _return_receipt(run: _Run, base: Base, item: Item, arrival: int, source: int) -> None:
    """参照到货行退 5，再参照采购退货单生成红字入库：都带来源行单位和换算率 5。"""
    head = {"cWhCode": base.wh, "dDate": run.env.today}
    request = {"id": arrival, "source_type": "arrival", "head": head, "lines": [{"source_line_id": source, "quantity": 5}]}
    back = _made(run, "purchase_return", request, "到货单生成采购退货单")
    _approve(run, "purchase_return", back)
    line = _want(run, "purchase_return", back, "采购退货单", (item.aux, 5, -1, -5))[0]
    request = {"id": back, "source_type": "purchase_return", "head": head, "lines": [{"source_line_id": line, "quantity": 5}]}
    doc = _made(run, "purchase_in", request, "采购退货单生成红字入库单")
    _want(run, "purchase_in", doc, "退货红字入库", (item.aux, 5, -1, -5))


def _requisition(run: _Run, base: Base, item: Item) -> tuple[int, int]:
    line = {"cinvcode": item.code, "fquantity": 10, "drequirdate": run.env.today}
    head = {"cdepcode": base.dep, "ddate": run.env.today}
    doc = _made(run, "purchase_requisition", {"head": head, "lines": [line]}, "新建请购单")
    if run.cell(q.requisition_num_sql(doc)) != "1":
        raise _Fail("请购单行件数应改 1 行")
    _approve(run, "purchase_requisition", doc)
    return doc, int(run.cell(q.line_sql("purchase_requisition", doc)))


def _order_edits(run: _Run, item: Item, po: int, line: int) -> None:
    main, aux = item.main, item.aux
    steps = (
        ("只改数量", {"iquantity": 4}, (aux, None, 1.6, 4)),
        ("改成主计量单位", {"cunitid": main}, (main, None, 4, 4)),
        ("改回辅计量单位（档案换算率 5）", {"cunitid": aux}, (aux, None, 0.8, 4)),
        ("同时给数量和件数", {"iquantity": 8, "inum": 3.2}, (aux, None, 3.2, 8)),
    )
    for what, cells, want in steps:
        _edit(run, "purchase_order", po, "订单" + what, _set(line, **cells))
        _want(run, "purchase_order", po, what, want)


def _long_rate(run: _Run, base: Base, item: Item) -> None:
    """数量 1、件数 3000：换算率除不尽，全部入库的件数仍是 3000。"""
    head = {"cvencode": base.ven, "cdepcode": base.dep, "cptcode": base.ptype, "dpodate": run.env.today}
    line = {"cinvcode": item.code, "iquantity": 1, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}
    po = _made(run, "purchase_order", {"head": head, "lines": [line]}, "新建换算率除不尽的订单")
    source = _want(run, "purchase_order", po, "订单缺省换算率 5", (item.aux, None, 0.2, 1))[0]
    _edit(run, "purchase_order", po, "订单改件数 3000", _set(source, iquantity=1, inum=3000))
    _want(run, "purchase_order", po, "订单件数 3000", (item.aux, None, 3000, 1))
    _approve(run, "purchase_order", po)
    request = {"id": po, "source_type": "purchase_order", "head": {"cWhCode": base.wh, "dDate": run.env.today},
               "lines": [{"source_line_id": source, "quantity": 1}]}
    doc = _made(run, "purchase_in", request, "换算率除不尽的订单入库")
    _want(run, "purchase_in", doc, "全部入库的件数", (item.aux, "0.000333", 3000, 1))


def _float_body(run: _Run) -> tuple[str, str]:
    base = _base(run)
    item = _item(run, base, _FLOAT)
    requisition, source = _requisition(run, base, item)
    head = {"cvencode": base.ven, "cptcode": base.ptype, "dpodate": run.env.today}
    request = {"id": requisition, "source_type": "purchase_requisition", "head": head,
               "lines": [{"source_line_id": source, "quantity": 2, "itaxprice": 10}]}
    po = _made(run, "purchase_order", request, "请购单生成订单")
    line = _want(run, "purchase_order", po, "请购生单带换算率 2.5", (item.aux, None, 0.8, 2))[0]
    _order_edits(run, item, po, line)
    _approve(run, "purchase_order", po)
    request = {"id": po, "source_type": "purchase_order", "head": {"cWhCode": base.wh, "dDate": run.env.today},
               "lines": [{"source_line_id": line, "quantity": 2}]}
    doc = _made(run, "purchase_in", request, "订单生成采购入库单")
    first = _want(run, "purchase_in", doc, "入库生单", (item.aux, 2.5, 0.8, 2))[0]
    _edit(run, "purchase_in", doc, "入库单改数量", _set(first, iquantity=3))
    _want(run, "purchase_in", doc, "入库改数量", (item.aux, 2.5, 1.2, 3))
    _edit(run, "purchase_in", doc, "入库单新增来源行", _add(line, 1))
    _want(run, "purchase_in", doc, "入库新增来源行", (item.aux, 2.5, 1.2, 3), (item.aux, 2.5, 0.4, 1))
    _long_rate(run, base, item)
    return "PASS", "请购 10（件数 4）生单带换算率 2.5；订单改数量、单位、件数后换算正确；入库带来源行单位和换算率，换算率除不尽时件数不变"


def _stock_up(run: _Run, base: Base, item: Item, rd_code: str) -> None:
    head = {"cWhCode": base.wh, "cRdCode": rd_code, "dDate": run.env.today}
    line = {"cInvCode": item.code, "iQuantity": 20, "cAssUnit": item.aux, "iInvExchRate": 2.5}
    doc = _made(run, "other_in", {"head": head, "lines": [line]}, "浮动换算存货的其他入库单")
    made = _want(run, "other_in", doc, "其他入库新增", (item.aux, 2.5, 8, 20))[0]
    _edit(run, "other_in", doc, "其他入库改数量", _set(made, iquantity=30))
    _want(run, "other_in", doc, "其他入库改数量", (item.aux, 2.5, 12, 30))
    _approve(run, "other_in", doc)


def _sale_body(run: _Run) -> tuple[str, str]:
    base = _base(run)
    parts = run.pick(q.pick_sale_sql(), 5)
    if parts is None:
        raise _NotApplicable("挑不到客户、销售类型、部门、业务员和入库类别")
    cus, st, dep, person, rd_code = (safe_lot(part) for part in parts)
    item = _item(run, base, _FLOAT)
    _stock_up(run, base, item, rd_code)
    head = {"cCusCode": cus, "cSTCode": st, "cDepCode": dep, "cPersonCode": person, "cBusType": "普通销售",
            **home_fields(run.env.bag), "dDate": run.env.today}
    line = {"cInvCode": item.code, "iQuantity": 10, "cunitid": item.aux, "inum": 4, "iTaxUnitPrice": 1,
            "iTaxRate": head["iTaxRate"], "dPreDate": (date.fromisoformat(run.env.today) + timedelta(days=3)).isoformat()}
    so = _made(run, "sale_order", {"head": head, "lines": [line]}, "新建销售订单")
    _approve(run, "sale_order", so)
    source = _want(run, "sale_order", so, "销售订单", (item.aux, 2.5, 4, 10))[0]
    request = {"id": so, "head": {"cWhCode": base.wh, "dDate": run.env.today},
               "lines": [{"source_line_id": source, "quantity": 5, "cWhCode": base.wh}]}
    dispatch = _made(run, "dispatch", request, "部分发货")
    sent = _want(run, "dispatch", dispatch, "发货生单", (item.aux, 2.5, 2, 5))[0]
    _edit(run, "dispatch", dispatch, "发货单改数量", _set(sent, iquantity=6))
    _want(run, "dispatch", dispatch, "发货改数量", (item.aux, 2.5, 2.4, 6))
    _approve(run, "dispatch", dispatch)
    out = _made(run, "sale_out", {"id": dispatch, "lines": [{"source_line_id": sent, "quantity": 6}]}, "生成销售出库单")
    _want(run, "sale_out", out, "销售出库", (item.aux, 2.5, 2.4, 6))
    return "PASS", "其他入库、销售订单、发货单（生单与改数量）、销售出库都保持换算率 2.5"


def _incoming_check_body(run: _Run) -> tuple[str, str]:
    why = _not_ready(run.env, run.spec, INCOMING.check_biz)
    if why:
        return "N/A", why
    item = run.pick(q.pick_qc_item_sql(), 1)
    if item is None:
        return "N/A", "挑不到要来料检验的固定换算存货"
    src = replace(source(run), inv=safe_lot(item[0]))
    picked = run.pick(q.pick_unit_sql(src.inv), 2)
    if picked is None:
        return "N/A", "来料检验存货的计量单位组里没有换算率大于 1 的其他单位"
    unit, rate = safe_lot(picked[0]), _dec(picked[1])
    qty = int(rate * 2)
    fill, head = _fill(run, 351), _head(run, src.project, src.person, 353, qmi_def_sql())
    arrival = arrive(run, [*order(run, src, qty, {"cunitid": unit}), src.wh], qty)
    inspect = inspected(run, "qm_incoming_inspect", arrival, fill, qty)
    line = {"source_line_id": int(inspect[1]), "quantity": qty, "fRegQuantity": qty, "fDisQuantity": 0}
    check = _made(run, INCOMING.source, {"id": inspect[0], "head": head, "lines": [line]}, "生成来料检验单")
    _approved(run, INCOMING.source, INCOMING.check_biz, check)
    request = {"id": check, "source_type": INCOMING.source, "head": {"cwhcode": src.wh},
               "lines": [{"source_line_id": check, "quantity": qty}]}
    doc = _made(run, "purchase_in", request, "参照来料检验单生成采购入库单")
    _want(run, "purchase_in", doc, "检验单入库", (unit, rate, 2, qty))
    return "PASS", f"来料检验单入库带单位 {unit}、换算率 {rate.normalize()}"


def _product_check_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(q.pick_product_check_sql(), 5)
    if parts is None:
        return "N/A", "挑不到检验单位不同于库存默认单位、还能入库的产品检验单"
    check, unit, rate, wh, rd_code = int(parts[0]), safe_lot(parts[1]), _dec(parts[2]), safe_lot(parts[3]), safe_lot(parts[4])
    request = {"id": check, "source_type": "qm_product_check", "head": {"cwhcode": wh, "crdcode": rd_code},
               "lines": [{"source_line_id": check, "quantity": 50}]}
    doc = _made(run, "product_in", request, "参照产品检验单生成产成品入库单")
    _want(run, "product_in", doc, "产成品入库", (unit, rate, Decimal(50) / rate, 50))
    return "PASS", f"产成品入库带检验单单位 {unit}、换算率 {rate.normalize()}"


def purchase_in_check_unit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _incoming_check_body)


def product_in_check_unit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _product_check_body)


def purchase_unit_fixed(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _fixed_body)


def purchase_unit_float(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _float_body)


def sale_unit_float(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _sale_body)


UNIT_SOURCE_OPS = {"purchase_unit_fixed": purchase_unit_fixed, "purchase_unit_float": purchase_unit_float,
                   "sale_unit_float": sale_unit_float,
                   "purchase_in_check_unit": purchase_in_check_unit, "product_in_check_unit": product_in_check_unit}


def unit_source_cases() -> list[CaseSpec]:
    routes = (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE, _ARC, _ARC_DELETE)
    rows_ = (
        ("purchase-unit-fixed", "purchase_unit_fixed", "固定换算、订单单位不同于库存单位：订单和到货单生成采购入库、改数量、新增来源行、退货红字入库",
         ("purchase_order", "arrival", "purchase_return", "purchase_in")),
        ("purchase-unit-float", "purchase_unit_float", "浮动换算：请购生订单、订单改数量和单位、采购入库带来源行换算率",
         ("purchase_requisition", "purchase_order", "purchase_in")),
        ("sale-unit-float", "sale_unit_float", "浮动换算：其他入库、销售订单、部分发货、销售出库保持换算率",
         ("other_in", "sale_order", "dispatch", "sale_out")),
        ("purchase-in-check-unit", "purchase_in_check_unit", "参照来料检验单的采购入库带检验单的辅计量单位",
         ("purchase_order", "arrival", "qm_incoming_inspect", "qm_incoming_check", "purchase_in")),
        ("product-in-check-unit", "product_in_check_unit", "参照产品检验单的产成品入库带检验单的辅计量单位",
         ("product_in",)),
    )
    cases = []
    for name, op, title, kinds in rows_:
        tags = frozenset(("stock", "archive", *("new:" + kind for kind in kinds)))
        if "check" in name:
            tags = frozenset(("stock", "wf", *("new:" + kind for kind in kinds)))
        cases.append(CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=tags, routes=routes))
    return cases
