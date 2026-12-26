"""已有行货位修改与台账回读回归用例（stock_positions_edit）。"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.binned_sale_out_sql import pos_sum_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_opening_sql import stock_state_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import havepo_sql
from co.e2e.casespec.stock_positions_edit_sql import (
    doc_pos_count_sql,
    invalid_pos_pick_sql,
    line_pos_sql,
    multibin_pick_sql,
    pos_line_ids_sql,
    row_pos_col_sql,
    sale_out_pick_sql,
    two_bins_pick_sql,
)
from co.e2e.casespec.tier2 import tier2_refused

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_CLEAR = "/v1/vouchers/position_clear"
_MEMO = "CO桥货位回归"
_VT_KIND = {"08": "other_in", "09": "other_out", "01": "purchase_in"}


def _pick(run: _Run) -> tuple[str, str, str, str, str, str, str]:
    parts = run.pick(two_bins_pick_sql(), 7)
    if parts is None:
        raise _NotApplicable("账套没有带至少 2 个末级货位的货位管理仓库")
    return tuple(parts)  # type: ignore[return-value]


def _psum(run: _Run, wh: str, pos: str, inv: str) -> Decimal:
    return _dec(run.cell(pos_sum_sql(wh, pos, inv)))


def _line_id(run: _Run, vt: str, doc: int) -> int:
    return int(run.cell(pos_line_ids_sql(vt, doc)))


def _make_in(run: _Run, ctx: tuple[str, str, str], pos: str, qty: int = 5) -> tuple[int, int]:
    wh, rd, inv = ctx
    head = {"ddate": run.env.today, "cwhcode": wh, "crdcode": rd, "cmemo": _MEMO}
    doc = run.made(_CREATE, {"type": "other_in", "head": head, "lines": [{"cinvcode": inv, "iquantity": qty, "iunitcost": 10, "cposition": pos}]}, "新建带货位入库")
    run.drop("other_in", doc)
    return doc, _line_id(run, "08", doc)


def _reassign(run: _Run) -> tuple[str, str]:
    wh, pa, pb, ri, _ro, inv, _ven = _pick(run)
    sa0, sb0 = _psum(run, wh, pa, inv), _psum(run, wh, pb, inv)
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    run.ok(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "cposition": pb}]}, "改货位")
    if run.cell(line_pos_sql("08", doc, lid)) != f"1|{pb}" or run.cell(row_pos_col_sql("rdrecords08", lid)) != pb:
        raise _Fail("改货位后 InvPosition 或表体 cPosition 不符")
    if (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa0, sb0 + 5):
        raise _Fail("改货位后 InvPositionSum 增量不符")
    run.settle(1)
    if (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa0, sb0):
        raise _Fail("删除后 InvPositionSum 未复原")
    return "PASS", f"other_in({doc}) {pa}->{pb} 台账与结存核对通过并复原"


def _reassign_with_add(run: _Run) -> tuple[str, str]:
    wh, pa, pb, ri, _ro, inv, _ven = _pick(run)
    sa0, sb0 = _psum(run, wh, pa, inv), _psum(run, wh, pb, inv)
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    lines = [{"op": "update", "line_id": lid, "cposition": pb}, {"op": "add", "cinvcode": inv, "iquantity": 4, "iunitcost": 10, "cposition": pb}]
    run.ok(_UPDATE, {"type": "other_in", "id": doc, "lines": lines}, "同请求改货位并向同货位增行")
    if run.cell(line_pos_sql("08", doc, lid)) != f"1|{pb}" or run.cell(doc_pos_count_sql("08", doc)) != "2|9.000000":
        raise _Fail(f"同请求改货位并增行后本单 InvPosition 不符：{run.cell(doc_pos_count_sql('08', doc))}")
    if (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa0, sb0 + 9):
        raise _Fail("同请求改货位并增行后 InvPositionSum 增量不符")
    run.settle(1)
    return "PASS", f"other_in({doc}) 同请求 {pa}->{pb} 且 op=add 到 {pb} 通过"


def _after_clear(run: _Run) -> tuple[str, str]:
    wh, pa, pb, ri, _ro, inv, _ven = _pick(run)
    sb0 = _psum(run, wh, pb, inv)
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    run.ok(_CLEAR, {"type": "other_in", "id": doc, "line_id": lid}, "取消货位")
    if run.cell(line_pos_sql("08", doc, lid)) != "0|":
        raise _Fail("取消货位后 InvPosition 仍有记录")
    run.ok(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "cposition": pb}]}, "清后重指派")
    if run.cell(line_pos_sql("08", doc, lid)) != f"1|{pb}" or _psum(run, wh, pb, inv) != sb0 + 5:
        raise _Fail("取消货位后重指派台账未补齐")
    run.settle(1)
    return "PASS", f"other_in({doc}) 取消货位后重指派 {pb} 台账重建通过"


def _clear_empty(run: _Run) -> tuple[str, str]:
    wh, pa, _pb, ri, _ro, inv, ven = _pick(run)
    sa0 = _psum(run, wh, pa, inv)
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    run.ok(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "cposition": ""}]}, "08空串清货位")
    if run.cell(line_pos_sql("08", doc, lid)) != "0|" or _psum(run, wh, pa, inv) != sa0:
        raise _Fail("08 cposition='' 后 InvPosition 未清空")
    run.settle(1)
    if ven and run.cell(havepo_sql()) != "1":
        phead = {"ddate": run.env.today, "cwhcode": wh, "cvencode": ven, "crdcode": ri, "cmemo": _MEMO}
        pdoc = run.made(_CREATE, {"type": "purchase_in", "head": phead, "lines": [{"cinvcode": inv, "iquantity": 5, "iunitcost": 10, "cposition": pa}]}, "新建采购入库")
        run.drop("purchase_in", pdoc)
        plid = _line_id(run, "01", pdoc)
        run.ok(_UPDATE, {"type": "purchase_in", "id": pdoc, "lines": [{"op": "update", "line_id": plid, "cposition": ""}]}, "01空串清货位")
        if run.cell(line_pos_sql("01", pdoc, plid)) != "0|":
            raise _Fail("01 cposition='' 后 InvPosition 未清空")
        run.settle(1)
        return "PASS", "08 与 01 cposition='' 清空货位台账通过"
    return "PASS", "08 cposition='' 清空货位台账通过；01 未测（没有供应商或账套不收无来源采购入库）"


def _reassign_dry(run: _Run) -> tuple[str, str]:
    wh, pa, pb, ri, _ro, inv, _ven = _pick(run)
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    sa1, sb1 = _psum(run, wh, pa, inv), _psum(run, wh, pb, inv)
    res = run.ok(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "cposition": pb}], "dry_run": True}, "预演改货位")
    if res.get("mode") != "rollback":
        raise _Fail(f"预演应 rollback，实际 {res.get('mode')}")
    if run.cell(line_pos_sql("08", doc, lid)) != f"1|{pa}" or (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa1, sb1):
        raise _Fail("预演改货位后货位台账发生了变化")
    run.settle(1)
    return "PASS", f"other_in({doc}) 预演改货位 {pa}->{pb} 台账未变"


def _multibin_409(run: _Run) -> tuple[str, str]:
    parts = run.pick(multibin_pick_sql(), 4)
    if parts is None:
        raise _NotApplicable("账套没有单行拆多条 InvPosition 的未审核库存单据")
    vt, doc_s, lid_s, pos = parts
    kind = _VT_KIND[vt]
    status, payload = run.send(_UPDATE, {"type": kind, "id": int(doc_s), "lines": [{"op": "update", "line_id": int(lid_s), "cposition": pos}]})
    if status != 409 or "多个货位" not in str(payload.get("message") or ""):
        raise _Fail(f"多货位行应 409「该行已指定多个货位」，实际 {status} {payload.get('message')}")
    return "PASS", f"多货位行({kind} {doc_s}/{lid_s}) 409 拒绝通过"


def _qty_binned_409(run: _Run) -> tuple[str, str]:
    wh, pa, _pb, ri, _ro, inv, _ven = _pick(run)
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    status, payload = run.send(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "iquantity": 3}]})
    if status != 409:
        raise _Fail(f"有货位行减数量应 409，实际 {status} {payload.get('message')}")
    if run.cell(line_pos_sql("08", doc, lid)) != f"1|{pa}":
        raise _Fail("拒绝后 InvPosition 被改动")
    run.settle(1)
    return "PASS", f"有货位行减数量拒绝 409：{payload.get('message')}"


def _invalid_400(run: _Run) -> tuple[str, str]:
    wh, pa, _pb, ri, _ro, inv, _ven = _pick(run)
    non_end, foreign, plain_wh = (run.pick(invalid_pos_pick_sql(wh), 3) or ["", "", ""])
    doc, lid = _make_in(run, (wh, ri, inv), pa, 5)
    for bad in [x for x in (non_end, foreign, "NO_SUCH_POS_999") if x]:
        st, pl = run.send(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": lid, "cposition": bad}]})
        if st != 400:
            raise _Fail(f"非法货位 {bad} 应 400，实际 {st} {pl.get('message')}")
    run.settle(1)
    if plain_wh:
        phead = {"ddate": run.env.today, "cwhcode": plain_wh, "crdcode": ri, "cmemo": _MEMO}
        pdoc = run.made(_CREATE, {"type": "other_in", "head": phead, "lines": [{"cinvcode": inv, "iquantity": 1}]}, "非货位仓入库")
        run.drop("other_in", pdoc)
        plid = _line_id(run, "08", pdoc)
        st, pl = run.send(_UPDATE, {"type": "other_in", "id": pdoc, "lines": [{"op": "update", "line_id": plid, "cposition": pa}]})
        if st != 400:
            raise _Fail(f"非货位仓填货位应 400，实际 {st} {pl.get('message')}")
        run.settle(1)
    return "PASS", "非末级 / 异仓 / 不存在货位与非货位仓填货位均 400 拒绝"


def _outbound(run: _Run) -> tuple[str, str]:
    wh, pa, pb, ri, ro, inv, _ven = _pick(run)
    if _psum(run, wh, pb, inv) > 0:
        raise _NotApplicable(f"货位 {pb} 已有存量，不能测零出库拒绝")
    _make_in(run, (wh, ri, inv), pa, 5)
    ohead = {"ddate": run.env.today, "cwhcode": wh, "crdcode": ro, "cmemo": _MEMO}
    odoc = run.made(_CREATE, {"type": "other_out", "head": ohead, "lines": [{"cinvcode": inv, "iquantity": 2, "cposition": pa}]}, "新建带货位出库")
    run.drop("other_out", odoc)
    olid = _line_id(run, "09", odoc)
    st, pl = run.send(_UPDATE, {"type": "other_out", "id": odoc, "lines": [{"op": "update", "line_id": olid, "cposition": pb}]})
    if st != 409 or pl.get("code") != "u8_rejected" or "零出库" not in str(pl.get("message") or ""):
        raise _Fail(f"出库改到空货位应 409 u8_rejected 零出库，实际 {st} {pl.get('code')} {pl.get('message')}")
    run.settle(2)
    return "PASS", f"出库单({odoc})改到空货位 {pb} 被 U8 拒绝 409：{pl.get('message')}"


def _outbound_ok(run: _Run) -> tuple[str, str]:
    wh, pa, pb, ri, ro, inv, _ven = _pick(run)
    sa0, sb0 = _psum(run, wh, pa, inv), _psum(run, wh, pb, inv)
    in_head = {"ddate": run.env.today, "cwhcode": wh, "crdcode": ri, "cmemo": _MEMO}
    in_lines = [{"cinvcode": inv, "iquantity": 6, "iunitcost": 10, "cposition": pa}, {"cinvcode": inv, "iquantity": 6, "iunitcost": 10, "cposition": pb}]
    in_doc = run.made(_CREATE, {"type": "other_in", "head": in_head, "lines": in_lines}, "补货两个货位")
    run.drop("other_in", in_doc)
    odoc = run.made(_CREATE, {"type": "other_out", "head": {"ddate": run.env.today, "cwhcode": wh, "crdcode": ro, "cmemo": _MEMO},
                              "lines": [{"cinvcode": inv, "iquantity": 2, "cposition": pa}]}, "新建09出库")
    run.drop("other_out", odoc)
    olid = _line_id(run, "09", odoc)
    run.ok(_UPDATE, {"type": "other_out", "id": odoc, "lines": [{"op": "update", "line_id": olid, "cposition": pb}]}, "09改货位")
    if run.cell(line_pos_sql("09", odoc, olid)) != f"1|{pb}" or (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa0 + 6, sb0 + 4):
        raise _Fail("09 改货位后 InvPosition 或 InvPositionSum 不符")
    note = f"other_out({odoc})"
    sa_parts = run.pick(sale_out_pick_sql(), 3)
    if sa_parts and sa_parts[0] == "0" and sa_parts[1] and sa_parts[2]:
        shead = {"ddate": run.env.today, "cwhcode": wh, "crdcode": ro, "ccuscode": sa_parts[1], "cdepcode": sa_parts[2], "cmemo": _MEMO}
        sdoc = run.made(_CREATE, {"type": "sale_out", "head": shead, "lines": [{"cinvcode": inv, "iquantity": 2, "cposition": pa}]}, "新建32出库")
        run.drop("sale_out", sdoc)
        slid = _line_id(run, "32", sdoc)
        run.ok(_UPDATE, {"type": "sale_out", "id": sdoc, "lines": [{"op": "update", "line_id": slid, "cposition": pb}]}, "32改货位")
        if run.cell(line_pos_sql("32", sdoc, slid)) != f"1|{pb}" or (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa0 + 6, sb0 + 2):
            raise _Fail("32 改货位后 InvPosition 或 InvPositionSum 不符")
        run.settle(1)
        note += f" + sale_out({sdoc})"
    run.settle(2)
    return "PASS", f"{note} 成功改货位 {pa}->{pb} 通过"


def _opening_reassign(run: _Run) -> tuple[str, str]:
    st_parts = run.pick(stock_state_sql(), 4)
    if st_parts is None or not st_parts[0] or st_parts[1] == "1" or st_parts[2] == "1":
        raise _NotApplicable("库存期初不可写（未启用、已月结或存货核算已期初记账）")
    wh, pa, pb, _ri, _ro, inv, _ven = _pick(run)
    sa0, sb0 = _psum(run, wh, pa, inv), _psum(run, wh, pb, inv)
    st, made = run.send(_CREATE, {"type": "stock_opening", "head": {"cwhcode": wh, "cmemo": _MEMO}, "lines": [{"cinvcode": inv, "iquantity": 5, "iunitcost": 10, "cposition": pa}]})
    if tier2_refused(st, made):
        raise _NotApplicable("非测试账套或未开第二级写入")
    if st != 200 or not isinstance(made.get("id"), int):
        raise _Fail(f"新建带货位期初失败：{st} {made.get('message')}")
    doc = made["id"]
    run.drop("stock_opening", doc)
    lid = _line_id(run, "34", doc)
    run.ok(_UPDATE, {"type": "stock_opening", "id": doc, "lines": [{"op": "update", "line_id": lid, "cposition": pb}]}, "期初改货位")
    if run.cell(line_pos_sql("34", doc, lid)) != f"1|{pb}" or (_psum(run, wh, pa, inv), _psum(run, wh, pb, inv)) != (sa0, sb0 + 5):
        raise _Fail("期初改货位后 InvPosition 或 InvPositionSum 不符")
    run.settle(1)
    return "PASS", f"stock_opening({doc}) 改货位 {pa}->{pb} 通过"


def _op(fn):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, fn)

    return run_op


STOCK_POS_EDIT_OPS = {
    "stock_pos_reassign": _op(_reassign),
    "stock_pos_reassign_with_add": _op(_reassign_with_add),
    "stock_pos_after_clear": _op(_after_clear),
    "stock_pos_clear_empty": _op(_clear_empty),
    "stock_pos_dry": _op(_reassign_dry),
    "stock_pos_multibin_409": _op(_multibin_409),
    "stock_pos_qty_binned_409": _op(_qty_binned_409),
    "stock_pos_invalid_400": _op(_invalid_400),
    "stock_pos_outbound": _op(_outbound),
    "stock_pos_outbound_ok": _op(_outbound_ok),
    "stock_pos_opening_reassign": _op(_opening_reassign),
}


def stock_pos_edit_cases() -> list[CaseSpec]:
    tags = frozenset(("new:other_in", "w:other_in", "new:other_out", "w:other_out", "stock"))
    open_tags = frozenset(("new:stock_opening", "w:stock_opening", "stock", "period:close"))
    return [
        CaseSpec("stock-pos-reassign", "已有行货位改写并核对 InvPosition / InvPositionSum", (),
                 (Step("custom", sql_name="stock_pos_reassign", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-reassign-with-add", "同请求改货位并向同货位增行核对本单 InvPosition", (),
                 (Step("custom", sql_name="stock_pos_reassign_with_add", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-reassign-after-clear", "取消货位后重新指定货位并重建台账", (),
                 (Step("custom", sql_name="stock_pos_after_clear", id_from="none"),), True, tags=tags, routes=(_CREATE, _CLEAR, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-reassign-clear-empty", "08 与 01 cposition='' 清空货位台账", (),
                 (Step("custom", sql_name="stock_pos_clear_empty", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-reassign-dry", "已有行改货位预演回滚，台账不变", (),
                 (Step("custom", sql_name="stock_pos_dry", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-multibin-409", "多货位行改货位拒绝 409", (),
                 (Step("custom", sql_name="stock_pos_multibin_409", id_from="none"),), True, tags=tags, routes=(_UPDATE,)),
        CaseSpec("stock-pos-qty-binned-409", "有货位行减数量拒绝 409 且台账不变", (),
                 (Step("custom", sql_name="stock_pos_qty_binned_409", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-invalid-400", "异仓 / 非末级 / 不存在货位与非货位仓填货位拒绝 400", (),
                 (Step("custom", sql_name="stock_pos_invalid_400", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-outbound", "出库单改到空货位被 U8 拒绝 409 零出库", (),
                 (Step("custom", sql_name="stock_pos_outbound", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-outbound-reassign", "出库单（09 / 32）改到有存货货位成功并核对台账", (),
                 (Step("custom", sql_name="stock_pos_outbound_ok", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-pos-opening-reassign", "带货位期初结存单（34）改货位成功并核对台账", (),
                 (Step("custom", sql_name="stock_pos_opening_reassign", id_from="none"),), True, tags=open_tags, routes=(_CREATE, _UPDATE, _DELETE)),
    ]
