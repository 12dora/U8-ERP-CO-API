"""同一行既有序列号又有货位的单据删除（stock-serials-bins），全程自建自删。

用例自己准备条件，跑完写回：打开库存选项「启用序列号管理」和一个货位仓库的序列号管理，按模板新建一个序列号管理的存货。
其他入库把一批序列号分两行放进两个货位并审核，再逐类新增或生成带序列号和货位的单据：其他入库、其他出库、材料出库、
采购入库（参照采购订单）、产成品入库（参照生产订单）、销售出库（参照已录序列号的发货单）。每张审核、弃审后删除，核对：
单据、货位记录、序列号明细都没有了；货位结存、现存量、待入待出、序列号状态和来源单据的累计数回到新增前。
另测限额领料生成的材料出库（撤回、连同限额领料单删除），以及清掉序列号之后 U8 拒绝清货位时整单不变。
账套没有对应模块或数据的步骤略过，结果说明里写明。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec import stock_serials_bins_sql as b
from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.limit_issue_gen import _Limit, _delete, _line, _outs
from co.e2e.casespec.made_inv import Made, made_guard, made_inventory
from co.e2e.casespec.made_inv_sql import shelf_made_pick_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_more import _with_havepo
from co.e2e.casespec.stock_multibin_sql import order_line_sql
from co.e2e.casespec.stock_plus import _dispatch, _Fail, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import po_line_sql
from co.e2e.casespec.stock_positions_edit_sql import two_bins_pick_sql
from co.e2e.casespec.stock_serials_site import (
    _CREATE, _DELETE, _FLAGS, _GEN, _GONE, _IN, _KINDS, _LOAD, _OUT, _STOCK, _VERIFY, Steps, _order, _purchase_order, _row, _Site,
    _with_serials, customer, run_steps,
)

_UPDATE = "/v1/vouchers/update"


class _BinSite(_Site):
    """货位仓库里的序列号存货：备货分两行放进两个货位。"""

    def __init__(self, run: _Run, inv: str, purchase: list[str], bins: list[str]) -> None:
        super().__init__(run, bins[0], inv, purchase)
        self.first, self.second = bins[1:3]

    def stock_rows(self) -> list[tuple[list[str], dict]]:
        return [(self.stock[:-1], {"cPosition": self.first}), (self.stock[-1:], {"cPosition": self.second})]

    def state(self) -> str:
        return self.run.cell(b.stock_sql(self.wh, self.inv))

    def held(self, kind: str, doc: int, count: int, rows: int, what: str) -> None:
        got, want = self.run.cell(b.doc_sql(_KINDS[kind], doc)), f"1|{rows}|{count}|{rows}|{count}"
        if got != want:
            raise _Fail(f"{what}：表头、表体、已录个数、货位记录、序列号明细应为 {want}，实为 {got}")


def _trip(site: _BinSite, kind: str, body: dict, serials: list[str], source: Callable[[], str] | None = None) -> None:
    """新增 → 审核 → 弃审 → 删除，删除后各表复原。"""
    run, inbound = site.run, kind in ("other_in", "purchase_in", "product_in")
    before, linked = site.state(), source() if source else ""
    doc = site.saved(kind, body, serials, kind, _GEN if "id" in body else _CREATE)
    site.held(kind, doc, len(serials), len(body["lines"]), kind + " 保存后")
    site.states(serials, _IN if inbound else _OUT, kind + " 保存后")
    site.audited(kind, doc)
    # 直接参照采购订单的入库到审核时才记到订单行上。
    if source and source() == linked:
        raise _Fail(f"{kind} 审核后来源累计数没有变：{linked}")
    site.states(serials, _STOCK if inbound else _GONE, kind + " 审核后")
    site.undo(2, serials, "" if inbound else _STOCK, kind + " 删除后")
    if (left := run.cell(b.doc_sql(_KINDS[kind], doc))) != "0|0|0|0|0":
        raise _Fail(f"{kind} 删除后仍有记录：{left}")
    if (after := site.state()) != before:
        raise _Fail(f"{kind} 删除后结存没有复原：{before} → {after}"[:240])
    if source and (back := source()) != linked:
        raise _Fail(f"{kind} 删除后来源累计数没有退回：{linked} → {back}")


def _free_rows(site: _BinSite, serials: list[str]) -> list[dict]:
    """两行：前面的序列号在第一个货位，最后一个在第二个货位。"""
    line = {"cInvCode": site.inv, "iUnitCost": 1}
    return [{**line, "iQuantity": len(part), "cPosition": pos, "serials": part}
            for part, pos in ((serials[:-1], site.first), (serials[-1:], site.second))]


def _other_in(site: _BinSite) -> None:
    sns = site.fresh(3)
    head = {"cWhCode": site.wh, "cRdCode": site.rd_in, "cDepCode": site.dep, "dDate": site.run.env.today}
    _trip(site, "other_in", {"head": head, "lines": _free_rows(site, sns)}, sns)


def _rolled_back(site: _BinSite) -> None:
    """清掉序列号之后 U8 拒绝清货位（货位结存被改成不够退）：409，序列号、货位和单据都没有动，改回后能删除。"""
    run, sns = site.run, site.fresh(2)
    head = {"cWhCode": site.wh, "cRdCode": site.rd_in, "cDepCode": site.dep, "dDate": run.env.today}
    line = {"cInvCode": site.inv, "iUnitCost": 1, "iQuantity": 2, "cPosition": site.first, "serials": sns}
    doc = site.saved("other_in", {"head": head, "lines": [line]}, sns, "其他入库", _CREATE)

    def put(qty: int) -> None:
        if run.cell(b.set_bin_sql(site.wh, site.inv, site.first, qty)) != "1":
            raise _Fail("没能改货位结存")

    put(0)
    try:
        before = site.state()
        status, payload = run.send(_DELETE, {"type": "other_in", "id": doc})
        if (status, payload.get("code")) != (409, "u8_rejected"):
            raise _Fail(f"货位存量不足时删除：应 409 u8_rejected，实为 {status} {payload.get('code')} {payload.get('message')}"[:240])
        site.held("other_in", doc, 2, 1, "删除被拒后")
        site.states(sns, _IN, "删除被拒后")
        if (after := site.state()) != before:
            raise _Fail(f"删除被拒后结存变了：{before} → {after}"[:240])
    finally:
        put(4)  # 备货 2 件加本单 2 件
    site.undo(1, sns, "", "改回结存后删除")


def _issued(kind: str) -> Callable[[_BinSite], None]:
    def step(site: _BinSite) -> None:
        head = {"cWhCode": site.wh, "cRdCode": site.rd_out, "cDepCode": site.dep, "dDate": site.run.env.today}
        lines = [{key: value for key, value in row.items() if key != "iUnitCost"} for row in _free_rows(site, site.stock)]
        _trip(site, kind, {"head": head, "lines": lines}, site.stock)

    return step


def _limit(site: _BinSite) -> None:
    """限额领料生成的材料出库单录上序列号和货位后，撤回、连同限额领料单删除。"""
    run, sns = site.run, site.stock[:2]
    before = site.state()
    doc = _Limit(run, [_line((site.wh, site.inv, ""), cdepcode=site.dep)])

    def pinned() -> int:
        out = doc.issue(2)[0]
        line = {"op": "update", "line_id": int(_outs(run, out)[0][10]), "serials": sns,
                "positions": [{"cposcode": site.first, "iquantity": 2}]}
        run.ok(_UPDATE, {"type": "material_out", "id": out, "lines": [line]}, "录序列号和货位")
        site.held("material_out", out, 2, 1, "录序列号和货位后")
        return out

    def gone(out: int, what: str) -> None:
        left = (run.cell(b.doc_sql("11", out)), site.state())
        if left != ("0|0|0|0|0", before):
            raise _Fail(f"{what}后没有复原：{left}，应为 {before}"[:240])
        site.states(sns, _STOCK, what + "后")

    out = pinned()
    run.ok(_DELETE, _delete(out), "撤回限额领料")
    gone(out, "撤回限额领料")
    out = pinned()
    run.settle(1)
    gone(out, "删除限额领料单")


def _purchase(site: _BinSite) -> None:
    run, sns = site.run, site.fresh(2)
    order = _purchase_order(site, 5)
    line = run.cell(po_line_sql(str(order)))
    row = {**_row(line, sns), "cposition": site.first}
    body = {"id": order, "head": {"cWhCode": site.wh}, "lines": [row]}
    _trip(site, "purchase_in", body, sns, lambda: run.cell(b.ordered_sql(line)))


def _product(site: _BinSite) -> None:
    run, sns = site.run, site.fresh(2)
    order = _order(site, site.inv, [])
    row = {**_row(run.cell(order_line_sql(order)), sns), "cposition": site.first}
    head = {"cwhcode": site.wh, "crdcode": site.rd_in, "ddate": run.env.today}
    _trip(site, "product_in", {"id": order, "source_type": "production_order", "head": head, "lines": [row]}, sns)


def _sale(site: _BinSite) -> None:
    """发货单已录同样的序列号：删除后发货单上的占用标记和累计出库数一起退回。"""
    run, sns = site.run, site.stock[:2]
    disp, line = _dispatch(run, _sale_order(run, [*customer(run), site.inv], 2), site.wh, 2, "")
    for sn in sns:
        if run.cell(q.dispatch_serial_sql(disp, line, site.wh, sn)) != "1":
            raise _Fail("没能给发货单写序列号")

    def linked() -> str:
        return run.cell(b.dispatched_sql(line)) + "|" + run.cell(q.dispatch_used_sql(disp))

    before, base, states = site.state(), linked(), site.serial_states()
    doc = site.saved("sale_out", {"id": disp, "lines": [{**_row(line, sns), "cposition": site.first}]}, sns, "销售出库")
    site.held("sale_out", doc, 2, 1, "销售出库保存后")
    if (used := linked()) != "2.00|0.00|" + ",".join(sns):
        raise _Fail(f"销售出库保存后发货单行的累计数和占用不对：{used}")
    site.audited("sale_out", doc)
    site.states(sns, _GONE, "销售出库审核后")
    run.settle(2)
    left = (run.cell(b.doc_sql("32", doc)), site.state(), linked(), site.serial_states())
    if left != ("0|0|0|0|0", before, base, states):
        raise _Fail(f"销售出库删除后没有复原：{left}，应为 {before}、{base}、{states}"[:400])


_STEPS: Steps = (
    ("其他入库", _other_in),
    ("删除被拒时整单不变", _rolled_back),
    ("其他出库", _issued("other_out")),
    ("材料出库", _issued("material_out")),
    ("限额领料的材料出库", _limit),
    ("采购入库参照采购订单", _purchase),
    ("产成品入库参照生产订单", _product),
    ("销售出库参照发货单", _sale),
)


def _body(run: _Run, made: Made) -> tuple[str, str]:
    parts, bins = run.pick(shelf_made_pick_sql(), 5), run.pick(two_bins_pick_sql(), 7)
    if parts is None or bins is None:
        raise _NotApplicable("账套没有外购简单存货作模板，或没有带两个末级货位的货位管理仓库")
    inv = made_inventory(run, made, parts[1], "9195", _FLAGS)
    site = _BinSite(run, inv, parts[2:], bins)
    return _with_havepo(run, lambda: _with_serials(run, [site.wh], lambda: run_steps(site, _STEPS)))


def _run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _body)


SERIALS_BINS_OPS = {"stock_serials_bins": _run_op}


def serials_bins_cases() -> list[CaseSpec]:
    kinds = ("other_in", "other_out", "material_out", "limit_issue", "purchase_order", "purchase_in", "production_order", "product_in",
             "sale_order", "dispatch", "sale_out")
    tags = frozenset({f"{verb}:{kind}" for kind in kinds for verb in ("new", "w")} | {"stock", "arc:inventory"})
    title = "同一行有序列号和货位的单据：新增、审核、弃审、删除，货位、序列号、结存和来源累计数复原"
    step = Step("custom", sql_name="stock_serials_bins", id_from="none")
    return [CaseSpec("stock-serials-bins", title, (), (step,), True, optional=True, observe=True, tags=tags,
                     routes=(_CREATE, _GEN, _LOAD, _UPDATE, _VERIFY, _DELETE))]
