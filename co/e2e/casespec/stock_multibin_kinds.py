"""一行多货位用例：采购入库、材料出库、产成品入库、销售出库（stock-multibin-kinds），全程自建自删。

采购入库参照自建采购订单（含修改时新增来源行）、无来源红字；材料出库无来源、参照生产订单；产成品入库参照产品检验单；
销售出库参照自建发货单。每种：一行分到两个货位 → 核对货位记录 → 按新的分配修改 → 审核、弃审 → 按行取消货位 → 删除；
全部删除后两个货位的货位存量与货位记录仍一致。账套没有数据的部分略过，全部略过记 N/A。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec import purchase_sourced_edit as pse
from co.e2e.casespec import stock_free_edit_sql as free
from co.e2e.casespec.arap_gen_sql import mo_alloc_sql
from co.e2e.casespec.binned_sale_out_sql import pos_sum_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_multibin import _CLEAR, _CREATE, _DELETE, _KIND, _VERIFY, _cycle_verify, _expect, _Site, _update
from co.e2e.casespec.stock_multibin_sql import alloc_inv_sql, drift_sql
from co.e2e.casespec.stock_plus import _dec, _dispatch, _guard, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import bin_split_sql, safe_lot

_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"


def _generated(site: _Site, vt: str, body: dict) -> int:
    kind = _KIND[vt]
    doc = site.run.made(_GEN, {"type": kind, **body}, "参照生成" + kind)
    site.run.drop(kind, doc)
    return doc


def _trip(site: _Site, vt: str, doc: int, sign: int = 1) -> None:
    """2 + 2 的一行改为 1 + 3，审核弃审后取消货位，再删除。"""
    run, kind = site.run, _KIND[vt]
    line = min(site.line_ids(vt, doc))
    _expect(kind + " 货位记录", site.bins(vt, doc, line), {site.a: 2 * sign, site.b: 2 * sign})
    _update(run, vt, doc, [{"op": "update", "line_id": line, "positions": site.split(1, 3)}])
    _expect(kind + " 修改后货位记录", site.bins(vt, doc, line), {site.a: sign, site.b: 3 * sign})
    _cycle_verify(run, vt, doc)
    others = {one: site.bins(vt, doc, one) for one in site.line_ids(vt, doc) if one != line}
    run.ok(_CLEAR, {"type": kind, "id": doc, "line_id": line}, "按行取消货位")
    _expect(kind + " 取消后该行货位记录", site.bins(vt, doc, line), {})
    _expect(kind + " 取消后其他行货位记录", {one: site.bins(vt, doc, one) for one in others}, others)
    run.settle(1)


def _purchase_order(site: _Site) -> str:
    run = site.run
    seed = pse._seed(run)
    po, first, second = pse._po_two(run, seed, 5)
    line = {"source_line_id": first, "quantity": 4, "positions": site.split(2, 2)}
    doc = _generated(site, "01", {"id": po, "source_type": "purchase_order",
                                  "head": {"cWhCode": site.wh, "dDate": run.env.today}, "lines": [line]})
    add = {"op": "add", "source_line_id": second, "iquantity": 2, "positions": site.split(1, 1)}
    _update(run, "01", doc, [add])
    _expect("新增来源行货位记录", site.bins("01", doc, max(site.line_ids("01", doc))), {site.a: 1, site.b: 1})
    _trip(site, "01", doc)
    return "采购入库（采购订单）"


def _purchase_red(site: _Site) -> str:
    """红字按各货位自己的数量核对结存：两个货位各有 2 个时出 2 + 2；一个货位出 3 个 409。"""
    run = site.run
    seed = pse._seed(run)
    site.stock_up(seed.inv1, 5)
    head = {"red": True, "cwhcode": site.wh, "cvencode": seed.ven, "cdepcode": seed.dep, "cptcode": seed.ptype, "ddate": run.env.today}
    line = {"cinvcode": seed.inv1, "iquantity": 4, "iunitcost": 10, "positions": site.split(2, 2)}
    have = _dec(run.cell(pos_sum_sql(site.wh, site.a, seed.inv1)))
    many = {**line, "iquantity": int(have) + 2, "positions": site.split(int(have) + 1, 1)}
    status, payload = run.send(_CREATE, {"type": "purchase_in", "head": head, "lines": [many]})
    _expect("红字超过一个货位的结存", (status, payload.get("code")), (409, "stock_shortage"))
    doc = run.made(_CREATE, {"type": "purchase_in", "head": head, "lines": [line]}, "无来源红字入库")
    run.drop("purchase_in", doc)
    _trip(site, "01", doc, -1)
    return "采购入库（无来源红字）"


def _material_free(site: _Site) -> str:
    run = site.run
    parts = run.pick(free.stock_free_pick_sql(), 8)
    if parts is None or parts[7].strip().lower() in ("1", "true"):
        return ""
    site.stock_up(site.inv, 5)
    head = {"cwhcode": site.wh, "crdcode": site.rd_out, "cdepcode": safe_lot(parts[2]), "ddate": run.env.today}
    line = {"cinvcode": site.inv, "iquantity": 4, "positions": site.split(2, 2)}
    doc = run.made(_CREATE, {"type": "material_out", "head": head, "lines": [line]}, "无来源材料出库")
    run.drop("material_out", doc)
    _trip(site, "11", doc)
    return "材料出库（无来源）"


def _material_mo(site: _Site) -> str:
    run = site.run
    parts = run.pick(mo_alloc_sql(), 3)
    if parts is None:
        return ""
    alloc = int(parts[1])
    site.stock_up(safe_lot(run.cell(alloc_inv_sql(alloc))), 5)
    head = {"cWhCode": site.wh, "cRdCode": site.rd_out, "dDate": run.env.today}
    line = {"source_line_id": alloc, "quantity": 4, "positions": site.split(2, 2)}
    _trip(site, "11", _generated(site, "11", {"id": int(parts[0]), "source_type": "production_order", "head": head, "lines": [line]}))
    return "材料出库（生产订单）"


def _product(site: _Site) -> str:
    parts = site.run.pick(free.qm04_plain_pick_sql(), 5)
    if parts is None:
        return ""
    check = int(parts[0])
    head = {"cwhcode": site.wh, "crdcode": site.rd_in, "ddate": site.run.env.today}
    line = {"source_line_id": check, "quantity": 4, "positions": site.split(2, 2)}
    _trip(site, "10", _generated(site, "10", {"id": check, "source_type": "qm_product_check", "head": head, "lines": [line]}))
    return "产成品入库（产品检验单）"


def _sale(site: _Site) -> str:
    run = site.run
    parts = run.pick(bin_split_sql(), 9)
    if parts is None:
        return ""
    site.stock_up(safe_lot(parts[4]), 5)
    disp, line = _dispatch(run, _sale_order(run, parts, 4), site.wh, 4, "")
    row = {"source_line_id": int(line), "quantity": 4, "positions": site.split(2, 2)}
    _trip(site, "32", _generated(site, "32", {"id": disp, "lines": [row]}))
    return "销售出库（发货单）"


def run_steps(run: _Run, steps: tuple[Callable[[_Site], str], ...]) -> tuple[str, str]:
    """逐步执行、每步清理；一步都没有数据记 N/A。做完货位存量与货位记录的差异不变。"""
    site = _Site(run)
    drift = run.cell(drift_sql(site.wh, site.inv))
    done = []
    for step in steps:
        note = step(site)
        run.settle(len(run.undo))
        if note:
            done.append(note)
    if not done:
        raise _NotApplicable("账套没有可用的来源单据")
    _expect("货位存量与货位记录不一致的货位数", run.cell(drift_sql(site.wh, site.inv)), drift)
    return "PASS", "一行两个货位：" + "、".join(done)


def _body(run: _Run) -> tuple[str, str]:
    return run_steps(run, (_purchase_order, _purchase_red, _material_free, _material_mo, _product, _sale))


def _run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


STOCK_MULTIBIN_KINDS_OPS = {"stock_multibin_kinds": _run_op}


def stock_multibin_kinds_cases() -> list[CaseSpec]:
    tags = frozenset({
        "new:purchase_order", "w:purchase_order", "new:purchase_in", "w:purchase_in", "new:other_in", "w:other_in",
        "new:material_out", "w:material_out", "new:product_in", "w:product_in", "w:qm_product_check",
        "new:sale_order", "w:sale_order", "new:dispatch", "w:dispatch", "new:sale_out", "w:sale_out", "stock",
    })
    title = "采购入库、材料出库、产成品入库、销售出库一行分到两个货位：新增或生单、修改、审核弃审、按行取消、删除"
    step = Step("custom", sql_name="stock_multibin_kinds", id_from="none")
    return [CaseSpec("stock-multibin-kinds", title, (), (step,), True, optional=True, tags=tags,
                     routes=(_CREATE, _GEN, _UPDATE, _CLEAR, _VERIFY, _DELETE))]
