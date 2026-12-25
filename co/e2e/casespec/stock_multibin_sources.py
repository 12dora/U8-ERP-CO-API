"""一行多货位用例：其余来源与改法（stock-multibin-sources），全程自建自删。

采购入库参照到货单、参照两张采购订单（sources）；产成品入库参照一张、两张自建的生产订单；材料出库参照两张生产订单；
销售出库同一发货行同一批号写两行 400、货位不存在 400，参照退货单（红字）；其他入库整单取消货位、取消后同时换存货并重新指定。账套没有数据的部分略过，全部略过记 N/A。
"""

from __future__ import annotations

from datetime import date, timedelta

from co.e2e.casespec import mfg_sources_sql as mfg
from co.e2e.casespec import purchase_sourced_edit as pse
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.srcless_sql import sale_pick_sql
from co.e2e.casespec.stock_multibin import _CLEAR, _CREATE, _DELETE, _VERIFY, _expect, _Site, _update
from co.e2e.casespec.stock_multibin_kinds import _GEN, _UPDATE, _generated, _trip, run_steps
from co.e2e.casespec.stock_multibin_sql import alloc_inv_sql, line_inv_sql, made_inv_sql, order_line_sql
from co.e2e.casespec.stock_plus import _dispatch, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import bin_split_sql, disp_line_sql, safe_lot


def _rows(site: _Site, parts: list[tuple[str, str]]) -> list[dict]:
    """两张来源各一行，每行 2 + 2。"""
    return [{"id": int(doc), "lines": [{"source_line_id": int(line), "quantity": 4, "positions": site.split(2, 2)}]} for doc, line in parts]


def _pair(site: _Site, vt: str, body: dict) -> None:
    doc = _generated(site, vt, body)
    for line in site.line_ids(vt, doc):
        _expect("每行货位记录", site.bins(vt, doc, line), {site.a: 2, site.b: 2})
    _trip(site, vt, doc)


def _arrival(site: _Site) -> str:
    run = site.run
    po, first, _second = pse._po_two(run, pse._seed(run), 5)
    row = {"source_line_id": first, "quantity": 4}
    arr = run.made(_GEN, {"type": "arrival", "id": po, "head": {"cWhCode": site.wh}, "lines": [row]}, "参照采购订单生成到货单")
    run.drop("arrival", arr)
    run.ok(_VERIFY, {"type": "arrival", "id": arr, "action": "verify"}, "审核到货单")
    run.unverify("arrival", arr)
    line = {"source_line_id": int(run.cell(arrival_line_sql(arr))), "quantity": 4, "positions": site.split(2, 2)}
    _trip(site, "01", _generated(site, "01", {"id": arr, "source_type": "arrival", "head": {"cWhCode": site.wh}, "lines": [line]}))
    return "采购入库（到货单）"


def _two_orders(site: _Site) -> str:
    seed = pse._seed(site.run)
    parts = [tuple(map(str, pse._po_two(site.run, seed, 5)[:2])) for _ in range(2)]
    _pair(site, "01", {"source_type": "purchase_order", "head": {"cWhCode": site.wh}, "sources": _rows(site, parts)})
    return "采购入库（两张采购订单）"


def _material_two(site: _Site) -> str:
    run = site.run
    parts = run.pick(mfg.two_orders_sql(), 5)
    if parts is None:
        return ""
    invs = {safe_lot(run.cell(alloc_inv_sql(int(alloc)))) for alloc in (parts[1], parts[3])}
    for inv in sorted(invs):
        site.stock_up(inv, 10)
    head = {"cWhCode": site.wh, "cRdCode": site.rd_out, "dDate": run.env.today}
    rows = _rows(site, [(parts[0], parts[1]), (parts[2], parts[3])])
    _pair(site, "11", {"source_type": "production_order", "head": head, "sources": rows})
    return "材料出库（两张生产订单）"


def _own_order(site: _Site, inv: str, dept: str) -> tuple[str, str]:
    """自建并审核一张非标准生产订单（10 个），返回 MoId、MoDId。"""
    run = site.run
    due = (date.fromisoformat(run.env.today) + timedelta(days=2)).isoformat()
    line = {"mo_class": 2, "inv_code": inv, "qty": 10, "start_date": run.env.today, "due_date": due, "dept_code": dept}
    order = run.made(_CREATE, {"type": "production_order", "head": {"remark": "CO桥多货位回归"}, "lines": [line]}, "新建生产订单")
    run.drop("production_order", order)
    run.ok(_VERIFY, {"type": "production_order", "id": order, "action": "verify"}, "审核生产订单")
    run.unverify("production_order", order)
    return str(order), run.cell(order_line_sql(order))


def _product_mo(site: _Site) -> str:
    """产成品入库参照一张、两张生产订单。"""
    run = site.run
    parts = run.pick(made_inv_sql(), 2)
    if parts is None:
        return ""
    first, second = (_own_order(site, *parts) for _ in range(2))
    head = {"cwhcode": site.wh, "crdcode": site.rd_in, "ddate": run.env.today}
    line = {"source_line_id": int(first[1]), "quantity": 4, "positions": site.split(2, 2)}
    body = {"id": int(first[0]), "source_type": "production_order", "head": head, "lines": [line]}
    _trip(site, "10", _generated(site, "10", body))
    _pair(site, "10", {"source_type": "production_order", "head": head, "sources": _rows(site, [first, second])})
    return "产成品入库（一张、两张生产订单）"


def _sale_refused(site: _Site, disp: int, line: str) -> None:
    good = {"source_line_id": int(line), "quantity": 2, "positions": site.split(1, 1)}
    missing = {**good, "positions": [{"cposcode": site.a, "iquantity": 1}, {"cposcode": "NOSUCHPOS", "iquantity": 1}]}
    for rows, field in (([good, dict(good)], "lines.1.source_line_id"), ([missing], "lines.0.positions.1.cposcode")):
        status, payload = site.run.send(_GEN, {"type": "sale_out", "id": disp, "lines": rows})
        if status == 200:
            site.run.drop("sale_out", int(payload["id"]))
        _expect("销售出库拒绝的状态和 field", (status, payload.get("field")), (400, field))


def _sale_line(site: _Site) -> str:
    run = site.run
    parts = run.pick(bin_split_sql(), 9)
    if parts is None:
        return ""
    site.stock_up(safe_lot(parts[4]), 5)
    disp, line = _dispatch(run, _sale_order(run, parts, 4), site.wh, 4, "")
    _sale_refused(site, disp, line)
    return "销售出库的拒绝"


def _sale_red(site: _Site) -> str:
    run = site.run
    cells = run.pick(sale_pick_sql(), 7)
    if cells is None:
        return ""
    head = {"ccuscode": cells[1], "cstcode": cells[2], "ddate": run.env.today, **({"cdepcode": cells[6]} if cells[6] else {})}
    line = {"cwhcode": site.wh, "cinvcode": cells[4], "iquantity": 4, "itaxunitprice": 1}
    status, payload = run.send(_CREATE, {"type": "sale_return", "head": head, "lines": [line]})
    if status == 409 and payload.get("code") == "state_mismatch":
        return ""  # 账套选项不许无来源退货
    ret = int(payload.get("id") or 0)
    _expect("新建无来源退货单", (status, payload.get("message")), (200, None))
    run.drop("sale_return", ret)
    run.ok(_VERIFY, {"type": "sale_return", "id": ret, "action": "verify"}, "审核退货单")
    run.unverify("sale_return", ret)
    row = {"source_line_id": int(run.cell(disp_line_sql(str(ret)))), "quantity": 4, "positions": site.split(2, 2)}
    _trip(site, "32", _generated(site, "32", {"id": ret, "source_type": "sale_return", "lines": [row]}), -1)
    return "销售出库（退货单，红字）"


def _whole_clear(site: _Site) -> str:
    """整单取消两行的货位；再在一次修改里换存货并指定货位，货位记录是新存货的。"""
    run = site.run
    doc = site.make("08", [site.row(2, 2), site.row(1, 1)])
    lines = site.line_ids("08", doc)
    cleared = run.ok(_CLEAR, {"type": "other_in", "id": doc}, "整单取消货位")
    _expect("整单取消的记录数", (cleared.get("cleared"), [site.bins("08", doc, one) for one in lines]), (4, [{}, {}]))
    other = pse._seed(run)
    inv = other.inv1 if other.inv1 != site.inv else other.inv2
    _update(run, "08", doc, [{"op": "update", "line_id": lines[0], "cinvcode": inv, "iquantity": 4, "positions": site.split(3, 1)},
                             {"op": "update", "line_id": lines[1], "positions": [{"cposcode": site.b, "iquantity": 2}]}])
    _expect("换存货后的货位记录", (site.bins("08", doc, lines[0]), run.cell(line_inv_sql("08", doc, lines[0]))), ({site.a: 3, site.b: 1}, inv))
    _expect("重新指定一个货位", site.bins("08", doc, lines[1]), {site.b: 2})
    return "其他入库（整单取消、换存货并重新指定）"


def _body(run: _Run) -> tuple[str, str]:
    return run_steps(run, (_whole_clear, _arrival, _two_orders, _material_two, _product_mo, _sale_line, _sale_red))


def _run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


STOCK_MULTIBIN_SOURCES_OPS = {"stock_multibin_sources": _run_op}


def stock_multibin_sources_cases() -> list[CaseSpec]:
    kinds = ("purchase_order", "arrival", "purchase_in", "other_in", "material_out", "product_in", "sale_order", "dispatch",
             "sale_return", "sale_out")
    tags = frozenset({f"{verb}:{kind}" for kind in kinds for verb in ("new", "w")} | {"w:qm_product_check", "w:production_order", "stock"})
    title = "一行分到两个货位的其余来源：到货单、多张来源、生产订单、退货单；整单取消、换存货并重新指定"
    step = Step("custom", sql_name="stock_multibin_sources", id_from="none")
    return [CaseSpec("stock-multibin-sources", title, (), (step,), True, optional=True, tags=tags,
                     routes=(_CREATE, _GEN, _UPDATE, _CLEAR, _VERIFY, _DELETE))]
