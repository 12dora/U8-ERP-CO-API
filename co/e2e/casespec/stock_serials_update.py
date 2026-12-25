"""修改单据时的序列号（stock-serials-update），全程自建自删；账套准备与写回同 stock-serials-gen。

其他入库、其他出库、采购入库（参照采购订单）、产成品入库（参照生产订单）、材料出库、调拨单、销售出库（参照发货单，含带改发货单）：
新建时不带或带序列号，再用 vouchers/update 补录、替换、清空、改数量、增行、删行、只改表头，每步核对每行的序列号明细和状态；
有备注的序列号在改别的行之后备注还在；拒绝路径（改数量没给序列号、出库不在库、改仓库）后单据和序列号不变；最后审核，证明 U8 认可。
"""

from __future__ import annotations

from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import Made, made_guard
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_multibin_sql import order_line_sql
from co.e2e.casespec.stock_plus import _dispatch, _Fail, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import po_line_sql
from co.e2e.casespec.stock_serials_site import (
    _CREATE, _DELETE, _GEN, _GONE, _IN, _KINDS, _LOAD, _OUT, _STOCK, _VERIFY, Steps, _order, _purchase_order, _row, _Site, customer, serials_site,
)

_UPDATE = "/v1/vouchers/update"
_NAME = "stock-serials-update"


class _Doc:
    """一张单据：改完核对每行的数量和序列号。want 是 [(数量, 序列号)]，按行主键排序。"""

    def __init__(self, site: _Site, kind: str, doc: int) -> None:
        self.site, self.run, self.kind, self.id = site, site.run, kind, doc
        self.qty = "iTVQuantity" if kind == "transfer" else "iQuantity"
        self.want: list[tuple[int, list[str]]] = []

    def lines(self) -> list[dict]:
        rows = self.run.ok(_LOAD, {"type": self.kind, "id": self.id}, "读取" + self.kind).get("lines") or []
        low = [{key.lower(): value for key, value in row.items()} for row in rows]
        return sorted(low, key=lambda row: int(row["autoid"]))

    def line_id(self, index: int) -> int:
        return int(self.lines()[index]["autoid"])

    def check(self, what: str) -> None:
        got = [(int(float(row[self.qty.lower()])), sorted(sn["sn"] for sn in row["serials"])) for row in self.lines()]
        if got != [(qty, sorted(serials)) for qty, serials in self.want]:
            raise _Fail(f"{self.kind} {what}：行应为 {self.want}，实为 {got}"[:240])
        detail = self.run.cell(q.detail_sql(_KINDS[self.kind], self.id))
        if detail != (every := ",".join(sn for _, serials in self.want for sn in sorted(serials))):
            raise _Fail(f"{self.kind} {what}：序列号明细应为 {every}，实为 {detail}"[:240])
        counts = self.run.cell(q.counts_sql(_KINDS[self.kind], self.id))
        if counts != (own := ",".join(str(len(serials)) for _, serials in self.want)):
            raise _Fail(f"{self.kind} {what}：各行已录个数应为 {own}，实为 {counts}"[:240])

    def edit(self, what: str, lines: list[dict], want: list[tuple[int, list[str]]], **more: object) -> None:
        body = {"type": self.kind, "id": self.id, **({"lines": lines} if lines else {}), **more}
        self.run.ok(_UPDATE, body, f"{self.kind} {what}")
        self.want = want
        self.check(what)

    def refused(self, what: str, body: dict, status: int, field: str | None) -> None:
        got, payload = self.run.send(_UPDATE, {"type": self.kind, "id": self.id, **body})
        if got != status or (field and payload.get("field") != field):
            raise _Fail(f"{self.kind} {what}：应 {status} {field or ''}，实为 {got} {payload.get('field')} {payload.get('message')}"[:240])
        self.check(what + "被拒绝后")


def _upd(line: int, **fields: object) -> dict:
    return {"op": "update", "line_id": line, **fields}


def _made(site: _Site, kind: str, head: dict, line: dict, serials: list[str] | None = None) -> _Doc:
    """新建一行 2 件的单据，serials 可不带。"""
    row = {"cInvCode": site.inv, ("iTVQuantity" if kind == "transfer" else "iQuantity"): 2, **line}
    if serials:
        row["serials"] = serials
    doc = _Doc(site, kind, site.run.made(_CREATE, {"type": kind, "head": head, "lines": [row]}, "新建" + kind))
    site.run.drop(kind, doc.id)
    doc.want = [(2, serials or [])]
    doc.check("新建后")
    return doc


def _head(site: _Site, rd: str) -> dict:
    return {"cWhCode": site.wh, "cRdCode": rd, "cDepCode": site.dep, "dDate": site.run.env.today}


def _other_in(site: _Site) -> None:
    """入库的全过程：补录 → 替换 → 加量 → 增行 → 改表头 → 删行 → 清空 → 再录 → 审核。"""
    a, b, c, d, e, f = site.fresh(6)
    doc = _made(site, "other_in", _head(site, site.rd_in), {"iUnitCost": 1})
    line = doc.line_id(0)
    doc.edit("补录序列号", [_upd(line, serials=[a, b])], [(2, [a, b])])
    site.states([a, b], _IN, "其他入库补录后")
    doc.edit("替换序列号", [_upd(line, serials=[a, c])], [(2, [a, c])])
    site.states([b], "", "其他入库替换后，换掉的序列号")
    doc.refused("改数量没给序列号", {"lines": [_upd(line, iQuantity=3)]}, 400, "lines.0.serials")
    doc.refused("入库已在库的序列号", {"lines": [_upd(line, serials=[a, site.stock[0]])]}, 409, None)
    doc.edit("加数量", [_upd(line, iQuantity=3, serials=[a, c, d])], [(3, [a, c, d])])
    if site.run.cell(q.set_memo_sql("08", doc.id, a, " 备注甲 ")) != "1":
        raise _Fail("没能给序列号写备注")
    add = {"op": "add", "cInvCode": site.inv, "iQuantity": 2, "iUnitCost": 1, "serials": [e, f]}
    doc.edit("增行", [add], [(3, [a, c, d]), (2, [e, f])])
    doc.edit("只改表头", [], [(3, [a, c, d]), (2, [e, f])], head={"cMemo": "CO桥序列号回归"})
    if (memo := site.run.cell(q.memo_sql("08", doc.id, a))) != "[备注甲][NULL][NULL]":
        raise _Fail(f"改其他内容后序列号备注和自定义项应为 [备注甲][NULL][NULL]，实为 {memo}")
    if site.wh2:
        doc.refused("改仓库", {"head": {"cWhCode": site.wh2}}, 409, None)
    doc.edit("删行", [{"op": "delete", "line_id": doc.line_id(1)}], [(3, [a, c, d])])
    site.states([e, f], "", "其他入库删行后，该行的序列号")
    doc.edit("清空序列号", [_upd(line, serials=[])], [(3, [])])
    doc.edit("清空后再录并减数量", [_upd(line, iQuantity=2, serials=[a, b])], [(2, [a, b])])
    site.audited("other_in", doc.id)
    site.states([a, b], _STOCK, "其他入库审核后")
    site.undo(2, [a, b, c, d, e, f], "", "其他入库删除后")


def _issue(site: _Site, kind: str, head: dict) -> None:
    """出库类：带序列号新建 → 换一件并加量 → 出库不在库被拒 → 审核、删除退回。"""
    a, b, c = site.stock[:3]
    doc = _made(site, kind, head, {}, [a, b])
    line = doc.line_id(0)
    doc.edit("换序列号", [_upd(line, serials=[a, c])], [(2, [a, c])])
    site.states([b], _STOCK, kind + " 换掉的序列号")
    site.states([a, c], _OUT, kind + " 换序列号后")
    doc.refused("出库不在库的序列号", {"lines": [_upd(line, serials=[a, site.fresh(1)[0]])]}, 409, None)
    doc.edit("加数量", [_upd(line, **{doc.qty: 3}, serials=[a, b, c])], [(3, [a, b, c])])
    doc.edit("减数量", [_upd(line, **{doc.qty: 1}, serials=[b])], [(1, [b])])
    site.audited(kind, doc.id)
    site.undo(2, [a, b, c], _STOCK, kind + " 删除后")


def _other_out(site: _Site) -> None:
    _issue(site, "other_out", _head(site, site.rd_out))


def _material_out(site: _Site) -> None:
    _issue(site, "material_out", _head(site, site.rd_out))


def _transfer(site: _Site) -> None:
    if not site.wh2:
        raise _NotApplicable("账套没有第二个仓库")
    head = {"dTVDate": site.run.env.today, "cOWhCode": site.wh, "cIWhCode": site.wh2, "cORdCode": site.rd_out, "cIRdCode": site.rd_in}
    _issue(site, "transfer", head)


def _purchase(site: _Site) -> None:
    """参照采购订单的采购入库：换序列号、改数量，审核后在库。"""
    a, b, c = site.fresh(3)
    order = _purchase_order(site, 5)
    body = {"id": order, "head": {"cWhCode": site.wh}, "lines": [_row(site.run.cell(po_line_sql(str(order))), [a, b])]}
    doc = _Doc(site, "purchase_in", site.saved("purchase_in", body, [a, b], "采购入库参照采购订单"))
    line = doc.line_id(0)
    doc.edit("换序列号", [_upd(line, serials=[a, c])], [(2, [a, c])])
    doc.edit("减数量", [_upd(line, iQuantity=1, serials=[c])], [(1, [c])])
    site.audited("purchase_in", doc.id)
    site.states([c], _STOCK, "采购入库审核后")
    site.undo(2, [a, b, c], "", "采购入库删除后")


def _product(site: _Site) -> None:
    """参照生产订单的产成品入库：换序列号、减数量，审核后在库。"""
    a, b, c = site.fresh(3)
    order = _order(site, site.inv, [])
    head = {"cwhcode": site.wh, "crdcode": site.rd_in, "ddate": site.run.env.today}
    body = {"id": order, "source_type": "production_order", "head": head, "lines": [_row(site.run.cell(order_line_sql(order)), [a, b])]}
    doc = _Doc(site, "product_in", site.saved("product_in", body, [a, b], "产成品入库参照生产订单"))
    line = doc.line_id(0)
    doc.edit("换序列号", [_upd(line, serials=[a, c])], [(2, [a, c])])
    doc.edit("减数量", [_upd(line, iQuantity=1, serials=[c])], [(1, [c])])
    site.audited("product_in", doc.id)
    site.states([c], _STOCK, "产成品入库审核后")
    site.undo(2, [a, b, c], "", "产成品入库删除后")


def _sale(site: _Site) -> None:
    """参照发货单的销售出库：换序列号；已审核时用 reverify 连同发货数量一起改（弃审、修改、审核在同一事务）。"""
    run, (a, b, c) = site.run, site.stock[:3]
    disp, source = _dispatch(run, _sale_order(run, [*customer(run), site.inv], 3), site.wh, 3, "")
    doc = _Doc(site, "sale_out", site.saved("sale_out", {"id": disp, "lines": [_row(source, [a, b])]}, [a, b], "销售出库参照发货单"))
    line = doc.line_id(0)
    doc.edit("换序列号", [_upd(line, serials=[a, c])], [(2, [a, c])])
    site.audited("sale_out", doc.id)
    doc.edit("重新审核", [_upd(line, iQuantity=1, serials=[c])], [(1, [c])], reverify=True)
    site.states([c], _GONE, "销售出库重新审核后")
    site.states([a, b], _STOCK, "销售出库重新审核后，换掉的序列号")
    site.undo(2, [a, b, c], _STOCK, "销售出库删除后")


_STEPS: Steps = (
    ("其他入库", _other_in), ("其他出库", _other_out), ("材料出库", _material_out), ("调拨单", _transfer),
    ("采购入库参照采购订单", _purchase), ("产成品入库参照生产订单", _product), ("销售出库参照发货单，含重新审核", _sale),
)


def _body(run: _Run, made: Made) -> tuple[str, str]:
    return serials_site(run, made, _STEPS)


def _run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _body)


SERIALS_UPDATE_OPS = {"stock_serials_update": _run_op}


def serials_update_cases() -> list[CaseSpec]:
    kinds = ("other_in", "other_out", "material_out", "transfer", "purchase_order", "purchase_in", "production_order", "product_in",
             "sale_order", "dispatch", "sale_out")
    tags = frozenset({f"{verb}:{kind}" for kind in kinds for verb in ("new", "w")} | {"stock"})
    title = "修改单据时的序列号：补录、替换、清空、改数量、增删行、只改表头，审核与删除后的状态，拒绝路径"
    step = Step("custom", sql_name="stock_serials_update", id_from="none")
    return [CaseSpec(_NAME, title, (), (step,), True, optional=True, observe=True, tags=tags,
                     routes=(_CREATE, _GEN, _UPDATE, _LOAD, _VERIFY, _DELETE))]
