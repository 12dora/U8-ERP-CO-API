"""参照生单与红字单据带序列号（stock-serials-gen），全程自建自删。

用例自己准备条件，跑完写回：打开库存选项「启用序列号管理」和两个仓库的序列号管理，按模板新建一个序列号管理的存货。
先用其他入库把一批序列号放进仓库，再逐项：采购入库参照采购订单（一张、两张 sources）和到货单、无来源红字采购入库；
材料出库参照生产订单、参照生产订单的红字退料、无来源红字；产成品入库参照生产订单；调拨单参照调拨申请单；
销售出库参照发货单、红字参照退货单；拒绝路径（个数不符、出库不在库）。之后是 stock_serials_more 的步骤：参照检验单、领料申请单，
混合明细行，销售出库拆成多张、多行。每张都核对序列号明细和 ST_SNState.iSNState，删除后状态退回。
账套没有对应模块或数据的步骤略过，结果说明里写明略过了哪些步骤和原因。
"""

from __future__ import annotations

from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import Made, made_guard
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.stock_multibin_sql import made_inv_sql, order_line_sql
from co.e2e.casespec.stock_plus import _dispatch, _Fail, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import disp_line_sql, po_line_sql
from co.e2e.casespec.stock_serials_more import MORE_STEPS, WF_ROUTES
from co.e2e.casespec.stock_serials_site import (
    _CREATE, _DELETE, _GEN, _GONE, _IN, _LOAD, _OUT, _STOCK, _VERIFY, Steps, _order, _purchase_order, _row, _Site, customer, serials_site,
)


def _refused(site: _Site, body: dict, status: int, field: str | None, what: str) -> None:
    got, payload = site.run.send(_GEN, body)
    if got == 200:
        site.run.drop(body["type"], int(payload["id"]))
    if got != status or (field and payload.get("field") != field):
        raise _Fail(f"{what}：应 {status} {field or ''}，实为 {got} {payload.get('field')} {payload.get('message')}"[:240])


def _purchase(site: _Site) -> None:
    run, sns = site.run, site.fresh(3)
    order = _purchase_order(site, 5)
    line = run.cell(po_line_sql(str(order)))
    head = {"cWhCode": site.wh}
    _refused(site, {"type": "purchase_in", "id": order, "head": head, "lines": [{**_row(line, sns), "quantity": 2}]},
             400, "lines.0.serials", "序列号个数与数量不符")
    _refused(site, {"type": "purchase_in", "id": order, "head": head, "lines": [_row(line, [site.stock[0]])]}, 409, None, "入库已在库的序列号")
    doc = site.saved("purchase_in", {"id": order, "head": head, "lines": [_row(line, sns)]}, sns, "采购入库参照采购订单")
    site.states(sns, _IN, "采购入库保存后")
    site.audited("purchase_in", doc)
    site.states(sns, _STOCK, "采购入库审核后")
    site.undo(2, sns, "", "采购入库删除后")
    first, second = site.fresh(2), site.fresh(1)
    other = _purchase_order(site, 5)
    sources = [{"id": order, "lines": [_row(line, first)]}, {"id": other, "lines": [_row(run.cell(po_line_sql(str(other))), second)]}]
    site.saved("purchase_in", {"source_type": "purchase_order", "head": head, "sources": sources}, first + second, "采购入库参照两张订单")


def _arrival(site: _Site) -> None:
    run, sns = site.run, site.fresh(2)
    order = _purchase_order(site, 5)
    row = {"source_line_id": int(run.cell(po_line_sql(str(order)))), "quantity": 4}
    arr = run.made(_GEN, {"type": "arrival", "id": order, "head": {"cWhCode": site.wh}, "lines": [row]}, "参照采购订单生成到货单")
    run.drop("arrival", arr)
    site.audited("arrival", arr)
    body = {"id": arr, "source_type": "arrival", "head": {"cWhCode": site.wh}, "lines": [_row(run.cell(arrival_line_sql(arr)), sns)]}
    doc = site.saved("purchase_in", body, sns, "采购入库参照到货单")
    site.states(sns, _IN, "采购入库参照到货单保存后")
    site.audited("purchase_in", doc)
    line = {"source_line_id": int(run.cell(arrival_line_sql(arr))), "quantity": 1}
    head = {"cWhCode": site.wh, "dDate": run.env.today}
    ret = run.made(_GEN, {"type": "purchase_return", "id": arr, "source_type": "arrival", "head": head, "lines": [line]}, "生成采购退货单")
    run.drop("purchase_return", ret)
    site.audited("purchase_return", ret)
    back = {"id": ret, "source_type": "purchase_return", "head": head, "lines": [_row(run.cell(arrival_line_sql(ret)), sns[:1])]}
    site.saved("purchase_in", back, sns[:1], "红字采购入库参照采购退货单")
    site.states(sns[:1], _OUT, "红字采购入库参照采购退货单保存后")
    site.undo(1, sns[:1], _STOCK, "红字采购入库参照采购退货单删除后")


def _red_free(site: _Site) -> None:
    """无来源红字：采购入库把在库的退出去，材料出库把已领的退回来。"""
    run, day = site.run, site.run.env.today
    back = [site.stock[0]]
    head = {"red": True, "cWhCode": site.wh, "cRdCode": site.rd_in, "cVenCode": site.ven, "cDepCode": site.dep,
            "cPTCode": site.ptype, "dDate": day}
    line = {"cInvCode": site.inv, "iQuantity": 1, "iUnitCost": 1, "serials": back}
    doc = site.saved("purchase_in", {"head": head, "lines": [line]}, back, "红字采购入库", _CREATE)
    site.states(back, _OUT, "红字采购入库保存后")
    site.audited("purchase_in", doc)
    site.states(back, _GONE, "红字采购入库审核后")
    site.undo(2, back, _STOCK, "红字采购入库删除后")
    head = {"cWhCode": site.wh, "cRdCode": site.rd_out, "cDepCode": site.dep, "dDate": day}
    line = {"cInvCode": site.inv, "iQuantity": 1, "serials": back}
    out = site.saved("material_out", {"head": head, "lines": [line]}, back, "材料出库", _CREATE)
    site.audited("material_out", out)
    site.saved("material_out", {"head": {**head, "red": True}, "lines": [line]}, back, "红字材料出库", _CREATE)
    site.states(back, _IN, "红字材料出库保存后")
    site.undo(1, back, _GONE, "红字材料出库删除后")
    site.undo(2, back, _STOCK, "材料出库删除后")
    head = {"cWhCode": site.wh, "cRdCode": site.rd_in, "cDepCode": site.dep, "dDate": day}
    line = {"cInvCode": site.inv, "iQuantity": -1, "serials": back}
    site.saved("other_in", {"head": head, "lines": [line]}, back, "红字其他入库", _CREATE)
    site.states(back, _OUT, "红字其他入库保存后")
    site.undo(1, back, _STOCK, "红字其他入库删除后")


def _material(site: _Site) -> None:
    run, sns = site.run, site.stock[:2]
    parts = run.pick(made_inv_sql(), 2)
    if parts is None:
        raise _NotApplicable("账套挑不到能做生产订单的存货")
    order = _order(site, parts[0], [{"inv_code": site.inv, "qty": 5, "wh_code": site.wh}])
    alloc = run.cell(q.alloc_line_sql(order))
    head = {"cWhCode": site.wh, "cRdCode": site.rd_out, "dDate": run.env.today}
    body = {"id": order, "source_type": "production_order", "head": head}
    _refused(site, {"type": "material_out", **body, "lines": [_row(alloc, site.fresh(1))]}, 409, None, "出库不在库的序列号")
    out = site.saved("material_out", {**body, "lines": [_row(alloc, sns)]}, sns, "材料出库参照生产订单")
    site.states(sns, _OUT, "材料出库保存后")
    site.audited("material_out", out)
    site.states(sns, _GONE, "材料出库审核后")
    back = {**body, "head": {**head, "red": True}, "lines": [_row(alloc, sns[:1])]}
    site.saved("material_out", back, sns[:1], "红字材料出库参照生产订单")
    site.states(sns[:1], _IN, "红字材料出库保存后")
    site.undo(1, sns[:1], _GONE, "红字材料出库删除后")
    site.undo(2, sns, _STOCK, "材料出库删除后")


def _product(site: _Site) -> None:
    run, sns = site.run, site.fresh(2)
    order = _order(site, site.inv, [])
    head = {"cwhcode": site.wh, "crdcode": site.rd_in, "ddate": run.env.today}
    body = {"id": order, "source_type": "production_order", "head": head, "lines": [_row(run.cell(order_line_sql(order)), sns)]}
    doc = site.saved("product_in", body, sns, "产成品入库参照生产订单")
    site.states(sns, _IN, "产成品入库保存后")
    site.audited("product_in", doc)
    site.states(sns, _STOCK, "产成品入库审核后")
    back = {**body, "head": {**head, "red": True}, "lines": [_row(run.cell(order_line_sql(order)), sns[:1])]}
    site.saved("product_in", back, sns[:1], "红字产成品入库参照生产订单")
    site.states(sns[:1], _OUT, "红字产成品入库保存后")
    site.undo(1, sns[:1], _STOCK, "红字产成品入库删除后")
    site.undo(2, sns, "", "产成品入库删除后")


def _transfer(site: _Site) -> None:
    run, sns = site.run, site.stock[:1]
    if not site.wh2:
        raise _NotApplicable("账套没有第二个仓库")
    head = {"dTVDate": run.env.today, "cOWhCode": site.wh, "cIWhCode": site.wh2, "cORdCode": site.rd_out, "cIRdCode": site.rd_in}
    line = {"cInvCode": site.inv, "iTVQuantity": 2, "iTvChkQuantity": 2}
    req = run.made(_CREATE, {"type": "transfer_request", "head": head, "lines": [line]}, "新建调拨申请单")
    run.drop("transfer_request", req)
    site.audited("transfer_request", req)
    body = {"id": req, "source_type": "transfer_request", "head": {"dTVDate": run.env.today},
            "lines": [_row(run.cell(q.request_line_sql(req)), sns)]}
    doc = site.saved("transfer", body, sns, "调拨单参照调拨申请单")
    site.states(sns, _OUT, "调拨单保存后")
    site.audited("transfer", doc)
    site.undo(2, sns, _STOCK, "调拨单删除后")


def _sold(site: _Site) -> tuple[list[str], list[str]]:
    """参照发货单生成销售出库（部分数量）并审核；返回客户等档案、出库的序列号。"""
    run, sns = site.run, site.stock[:2]
    parts = customer(run)
    disp, line = _dispatch(run, _sale_order(run, [*parts, site.inv], 3), site.wh, 3, "")
    doc = site.saved("sale_out", {"id": disp, "lines": [_row(line, sns)]}, sns, "销售出库参照发货单")
    site.states(sns, _OUT, "销售出库保存后")
    site.audited("sale_out", doc)
    site.states(sns, _GONE, "销售出库审核后")
    return parts, sns


def _sale(site: _Site) -> None:
    _sold(site)


def _sale_red(site: _Site) -> None:
    parts, sns = _sold(site)
    run = site.run
    head = {"ccuscode": parts[0], "cstcode": parts[1], "cdepcode": parts[2], "ddate": run.env.today}
    row = {"cwhcode": site.wh, "cinvcode": site.inv, "iquantity": 1, "itaxunitprice": 1}
    status, payload = run.send(_CREATE, {"type": "sale_return", "head": head, "lines": [row]})
    if status == 409 and payload.get("code") == "state_mismatch":
        raise _NotApplicable("账套选项不许无来源退货")
    ret = int(payload.get("id") or 0)
    if status != 200 or not ret:
        raise _Fail(f"新建无来源退货单：{status} {payload.get('message')}"[:240])
    run.drop("sale_return", ret)
    site.audited("sale_return", ret)
    back = {"id": ret, "source_type": "sale_return", "lines": [_row(run.cell(disp_line_sql(str(ret))), sns[:1])]}
    site.saved("sale_out", back, sns[:1], "红字销售出库参照退货单")
    site.states(sns[:1], _IN, "红字销售出库保存后")
    site.undo(1, sns[:1], _GONE, "红字销售出库删除后")


_STEPS: Steps = (
    ("采购入库参照采购订单", _purchase),
    ("采购入库参照到货单、采购退货单", _arrival),
    ("无来源红字", _red_free),
    ("材料出库参照生产订单", _material),
    ("产成品入库参照生产订单", _product),
    ("调拨单参照调拨申请单", _transfer),
    ("销售出库参照发货单", _sale),
    ("红字销售出库参照退货单", _sale_red),
    *MORE_STEPS,
)


def _body(run: _Run, made: Made) -> tuple[str, str]:
    return serials_site(run, made, _STEPS)


def _run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _body)


SERIALS_GEN_OPS = {"stock_serials_gen": _run_op}


def serials_gen_cases() -> list[CaseSpec]:
    kinds = ("other_in", "purchase_order", "arrival", "purchase_in", "material_out", "production_order", "product_in",
             "transfer_request", "transfer", "sale_order", "dispatch", "sale_return", "sale_out", "material_app",
             "qm_incoming_inspect", "qm_incoming_check", "qm_product_inspect", "qm_product_check")
    tags = frozenset({f"{verb}:{kind}" for kind in kinds for verb in ("new", "w")} | {"stock", "wf"})
    title = "参照生单（含 sources）与红字单据带序列号：明细、读取、状态、删除后退回和拒绝路径"
    step = Step("custom", sql_name="stock_serials_gen", id_from="none")
    return [CaseSpec("stock-serials-gen", title, (), (step,), True, optional=True, observe=True, tags=tags,
                     routes=(_CREATE, _GEN, _LOAD, _VERIFY, _DELETE, *WF_ROUTES))]
