"""采购扩展修改补充用例：超订单容差上限、红字发票加行、QM03 入库加量、外币请购单改备注。"""

from __future__ import annotations

from datetime import datetime
from decimal import Decimal

from co.e2e.account_values import NO_FOREIGN, fx_currency, tax_rate
from co.e2e.casespec import pu_settle_manual_sql as sm_sql
from co.e2e.casespec import purchase_edit_extra_sql as mq
from co.e2e.casespec import purchase_sourced_edit_sql as pq
from co.e2e.casespec.bom_qty_sql import digits_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rowcount
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_settle_manual import _line_id, _made_verified
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPD = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
CASE_CAP_RED = "purchase-cap-and-red-inv"
CASE_QM_UPD = "purchase-in-qm-update-more"
CASE_CAP_ROUND = "purchase-po-cap-rounding"
CASE_REQ_FX = "purchase-req-fx-memo"


def _expect(ok: bool, msg: str) -> None:
    if not ok:
        raise _Fail(msg)


def _refuse(run: _Run, route: str, body: dict, want: int | tuple[int, str], what: str) -> None:
    want_status, want_code = want if isinstance(want, tuple) else (want, "")
    status, payload = run.send(route, body)
    code = str(payload.get("code") or "")
    ok = status == want_status and (not want_code or code == want_code)
    _expect(ok, f"{what} 应 {want_status} {want_code}，实际 {status} {code} {payload.get('message')}")


def _inv_code(tag: str) -> str:
    return tag + datetime.now().strftime("%m%d%H%M%S")


def _want_qty(run: _Run, sql: str, want: str, what: str) -> None:
    got = str(_dec(run.cell(sql)).normalize())
    _expect(got == want, f"{what} 应为 {want}，实际 {got}")


def _test_over_po_cap(run: _Run) -> str:
    """按 PU.bOverPO + fInExcess 验证到货单生单与修改超订单上限（含回写与删后归零）。"""
    raw = run.pick(mq.pick_excess_sql(), 7)
    if raw is None:
        return "无 0 < fInExcess <= 1 外购存货，跳过超订单容差"
    inv, excess, opt = safe_lot(raw[0]), _dec(raw[1]), raw[2].strip().lower() in ("1", "true")
    wh, ven, dep, pt = (safe_lot(x) for x in raw[3:7])
    po = _made_verified(run, _CREATE, {
        "type": "purchase_order",
        "head": {"cvencode": ven, "cdepcode": dep, "cptcode": pt, "dpodate": run.env.today, "cmemo": "PU-CAP"},
        "lines": [{"cinvcode": inv, "iquantity": 10, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}],
    }, "建容差采购订单 10")
    l1 = _line_id(run.cell(mq.po_first_line_sql(po)), "容差订单行")
    cap = (Decimal(10) * (Decimal(1) + excess)).quantize(Decimal("0.01")) if opt else Decimal(10)
    over = cap + Decimal(1)
    # 到货单生单超上限由 U8 自行拒绝并透传原文（u8_rejected）
    _refuse(run, _GEN, {"type": "arrival", "id": po, "head": {"cWhCode": wh, "dDate": run.env.today},
                        "lines": [{"source_line_id": l1, "quantity": float(over)}]},
            (409, "u8_rejected"), f"到货单生单超上限 {over}")
    arr = run.made(_GEN, {"type": "arrival", "id": po, "head": {"cWhCode": wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": l1, "quantity": float(cap)}]}, f"到货单生单至上限 {cap}")
    run.drop("arrival", arr)
    al1 = _line_id(run.cell(sm_sql.arrival_line_sql(arr)), "到货行")
    # 到货单修改超上限由桥 PuPoCap 拦截
    _refuse(run, _UPD, {"type": "arrival", "id": arr, "lines": [{"op": "update", "line_id": al1, "iquantity": float(over)}]},
            409, f"到货单修改超上限 {over}")
    run.settle(1)
    _expect(run.cell(pq.po_arr_all_sql(l1)) == "0.00|0.00|0.00", "删容差到货单后订单累计数应归零")
    run.settle(2)
    return f"超订单上限(bOverPO={opt}, cap={cap}, 生单/修改超 {over} 409)通过"


def _qty_digits(run: _Run) -> int:
    got = run.cell(digits_sql())
    return int(got) if got.isdigit() else 6


def _test_cap_rounding(run: _Run) -> str:
    """超订单上限按 U8 回写的舍入口径核对：订单 2 加一个最小单位，两行各改到 1 加半个单位应 409。"""
    digits = _qty_digits(run)
    raw = run.pick(mq.pick_excess_sql("ISNULL(i.fInExcess, 0) = 0"), 7)
    if raw is None or not 0 <= digits <= 4:
        raise _NotApplicable("挑不到没有超额上限的外购存货，或账套数量小数位超过 4")
    inv, wh, ven, dep, pt = (safe_lot(raw[at]) for at in (0, 3, 4, 5, 6))
    unit = Decimal(1).scaleb(-digits)
    po = _made_verified(run, _CREATE, {
        "type": "purchase_order",
        "head": {"cvencode": ven, "cdepcode": dep, "cptcode": pt, "dpodate": run.env.today, "cmemo": "PU-CAP"},
        "lines": [{"cinvcode": inv, "iquantity": str(2 + unit), "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}],
    }, "建采购订单")
    l1 = _line_id(run.cell(mq.po_first_line_sql(po)), "订单行")
    was = raw[2].strip()
    closed = was.lower() in ("1", "true")
    if closed:
        _expect(rowcount(run.env, run.spec, mq.over_po_set_sql("False", was)) == 1, "关闭超订单到货应改 1 行")
    try:
        _rounded_cap(run, (po, l1, wh), unit)
    finally:
        if closed:
            rowcount(run.env, run.spec, mq.over_po_set_sql(was, "False"))
    return f"超订单上限按舍入后的数量核对（小数位 {digits}）"


def _rounded_cap(run: _Run, source: tuple[int, int, str], unit: Decimal) -> None:
    po, l1, wh = source
    arr = run.made(_GEN, {"type": "arrival", "id": po, "head": {"cWhCode": wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": l1, "quantity": 1}]}, "到货单第一行")
    run.drop("arrival", arr)
    first = _line_id(run.cell(sm_sql.arrival_line_sql(arr)), "到货行")
    run.ok(_UPD, {"type": "arrival", "id": arr,
                  "lines": [{"op": "add", "source_line_id": l1, "iquantity": 1}]}, "到货单加一行")
    second = _line_id(run.cell(mq.arrival_last_line_sql(arr)), "到货第二行")

    def change(more: str) -> dict:
        lines = [{"op": "update", "line_id": line, "iquantity": str(1 + Decimal(more) * unit)} for line in (first, second)]
        return {"type": "arrival", "id": arr, "lines": lines}

    _refuse(run, _UPD, change("0.5"), 409, "两行舍入后超订单")
    run.ok(_UPD, change("0.4"), "两行舍入后不超订单")
    # 超出账套小数位的数量留在行上时 U8 拒绝删除到货单（累计数按舍入后的数记）。
    run.ok(_UPD, change("0"), "改回整数")
    run.settle(1)


def _test_red_invoice_add(run: _Run) -> str:
    """红字采购发票新增行（op=add）、预演、超剩余 409 与删除归零。"""
    raw = run.pick(mq.pick_stock_two_sql(), 6)
    if raw is None:
        raise _NotApplicable("挑不到同一非货位仓内可用量 >= 5 的 2 个外购存货")
    wh, ven, dep, pt, inv1, inv2 = (safe_lot(x) for x in raw)
    pin = _made_verified(run, _CREATE, {
        "type": "purchase_in",
        "head": {"red": True, "cwhcode": wh, "cvencode": ven, "cdepcode": dep, "cptcode": pt,
                 "ddate": run.env.today, "cmemo": "PU-RED"},
        "lines": [
            {"cinvcode": inv1, "iquantity": 3, "ioricost": 10, "itaxrate": tax_rate(run.env.bag)},
            {"cinvcode": inv2, "iquantity": 3, "ioricost": 12, "itaxrate": tax_rate(run.env.bag)},
        ],
    }, "新建两行无来源红字采购入库")
    rp = run.pick(pq.rd01_two_lines_sql(pin), 2)
    _expect(rp is not None, f"读不到红字入库 {pin} 两行")
    rl1, rl2 = int(rp[0]), int(rp[1])
    inv = run.made(_GEN, {
        "type": "purchase_invoice", "id": pin,
        "head": {"cPBVCode": _inv_code("PVR"), "cPBVBillType": "01", "dPBVDate": run.env.today},
        "lines": [{"source_line_id": rl1, "quantity": 1}],
    }, "红字采购发票生单 1")
    run.drop("purchase_invoice", inv)
    il1 = _line_id(run.cell(sm_sql.bill_line_sql(inv)), "红字发票行")
    run.ok(_UPD, {"type": "purchase_invoice", "id": inv, "dry_run": True,
                  "lines": [{"op": "add", "source_line_id": rl2, "ipbvquantity": 2}]}, "红字发票预演加行")
    _want_qty(run, pq.rd01_billed_sql(rl2), "0", "红字发票预演加行后入库行2 iSumBillQuantity")
    run.ok(_UPD, {"type": "purchase_invoice", "id": inv, "lines": [
        {"op": "update", "line_id": il1, "ipbvquantity": 2, "ioricost": 15, "itaxrate": tax_rate(run.env.bag)},
        {"op": "add", "source_line_id": rl2, "ipbvquantity": 2, "ioricost": 14, "itaxrate": tax_rate(run.env.bag)},
    ]}, "红字发票加量并新增行")
    _want_qty(run, pq.rd01_billed_sql(rl1), "-2", "红字发票修改后行1 iSumBillQuantity")
    _want_qty(run, pq.rd01_billed_sql(rl2), "-2", "红字发票新增行后行2 iSumBillQuantity")
    _refuse(run, _UPD, {"type": "purchase_invoice", "id": inv, "lines": [{"op": "update", "line_id": il1, "ipbvquantity": 4}]},
            409, "红字发票超剩余加量")
    run.settle(1)
    _want_qty(run, pq.rd01_billed_sql(rl1), "0", "删红字发票后行1 iSumBillQuantity 归零")
    _want_qty(run, pq.rd01_billed_sql(rl2), "0", "删红字发票后行2 iSumBillQuantity 归零")
    return f"红字发票 {inv} 加行+改量+归零通过"


def _cap_red_body(run: _Run) -> tuple[str, str]:
    n1 = _test_over_po_cap(run)
    n2 = _test_red_invoice_add(run)
    return "PASS", f"{n1}；{n2}"


def _qm_upd_body(run: _Run) -> tuple[str, str]:
    raw = run.pick(mq.qm03_pick_sql(), 5)
    if raw is None:
        raise _NotApplicable("账套挑不到已审核、非合并且剩余 >= 4 的 QM03 来料检验单")
    chk, aid, pid, cap, wh = int(raw[0]), int(raw[1]), int(raw[2]), _dec(raw[3]), safe_lot(raw[4])
    base = tuple(_dec(x) for x in run.cell(mq.qm03_levels_sql(chk, aid, pid)).split("|"))
    pin = run.made(_GEN, {
        "type": "purchase_in", "id": chk, "source_type": "qm_incoming_check",
        "head": {"cWhCode": wh, "dDate": run.env.today, "cmemo": "PU-QM03"},
        "lines": [{"source_line_id": chk, "quantity": 2}],
    }, "QM03 生采购入库 2")
    run.drop("purchase_in", pin)
    rl1 = _line_id(run.cell(sm_sql.rd_line_sql(pin)), "QM03 入库行")
    run.ok(_UPD, {"type": "purchase_in", "id": pin, "dry_run": True,
                  "lines": [{"op": "update", "line_id": rl1, "iquantity": 4}]}, "QM03 入库预演加量")
    mid = tuple(_dec(x) for x in run.cell(mq.qm03_levels_sql(chk, aid, pid)).split("|"))
    _expect(mid == tuple(b + 2 for b in base), f"预演后三处累计数应为 +2，实际 {mid}")
    run.ok(_UPD, {"type": "purchase_in", "id": pin,
                  "lines": [{"op": "update", "line_id": rl1, "iquantity": 4}]}, "QM03 入库加量 2→4")
    up = tuple(_dec(x) for x in run.cell(mq.qm03_levels_sql(chk, aid, pid)).split("|"))
    _expect(up == tuple(b + 4 for b in base), f"加量后三处累计数应为 +4，实际 {up}")
    _refuse(run, _UPD, {"type": "purchase_in", "id": pin,
                        "lines": [{"op": "update", "line_id": rl1, "iquantity": int(cap) + 5}]},
            409, "QM03 入库超剩余加量")
    run.settle(1)
    back = tuple(_dec(x) for x in run.cell(mq.qm03_levels_sql(chk, aid, pid)).split("|"))
    _expect(back == base, f"删 QM03 入库后三处累计数应回退到 {base}，实际 {back}")
    return "PASS", f"QM03 {chk} → 入库 {pin} 加量 2→4、超量 409 与三处累计数归零通过"


def _req_fx_body(run: _Run) -> tuple[str, str]:
    """自建未审核请购单并把新建行标为外币，验证仅改备注保留外币汇率与数量，改数量保留币种与汇率，随后删除。"""
    fx = fx_currency(run.env.bag)
    if not fx:
        raise _NotApplicable(NO_FOREIGN)
    seed = run.pick(mq.fx_req_seed_sql(fx), 4)
    if seed is None:
        raise _NotApplicable("账套缺少可用外购存货/末级部门")
    dep, inv1, exch = safe_lot(seed[0]), safe_lot(seed[1]), seed[3].strip()
    old_memo, tag, rate = "REQ-FX-INIT", "REQ-FX-MEMO", "7.1000"
    doc = run.made(_CREATE, {
        "type": "purchase_requisition",
        "head": {"cdepcode": dep, "ddate": run.env.today, "cmemo": old_memo},
        "lines": [{"cinvcode": inv1, "fquantity": 5, "ioricost": 10, "ipertaxrate": tax_rate(run.env.bag)}],
    }, "新建请购单")
    run.drop("purchase_requisition", doc)
    lid = _line_id(run.cell(mq.req_first_line_sql(doc)), "请购单行")
    _expect(run.cell(mq.req_mark_fx_sql(doc, exch, "7.1")) == "1", "标记新建请购单行为外币失败")
    run.ok(_UPD, {"type": "purchase_requisition", "id": doc, "dry_run": True,
                  "head": {"cmemo": tag}}, "外币请购单预演改备注")
    _expect(run.cell(mq.req_state_sql(doc, lid)) == f"{old_memo}|{exch}|{rate}|5.00", "预演不应改动外币请购单")
    run.ok(_UPD, {"type": "purchase_requisition", "id": doc, "head": {"cmemo": tag}}, "外币请购单改备注")
    _expect(run.cell(mq.req_state_sql(doc, lid)) == f"{tag}|{exch}|{rate}|5.00", "改备注应保留外币币种、汇率与数量")
    run.ok(_UPD, {"type": "purchase_requisition", "id": doc,
                  "lines": [{"op": "update", "line_id": lid, "fquantity": 6}]}, "外币请购单改数量")
    _expect(run.cell(mq.req_state_sql(doc, lid)) == f"{tag}|{exch}|{rate}|6.00", "改数量应保留外币币种与汇率")
    run.settle(1)
    return "PASS", f"自建外币请购单 {doc} 改备注、改数量保留 {exch}/{rate}，已删"


def purchase_cap_and_red_inv(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _cap_red_body)


def purchase_in_qm_update_more(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _qm_upd_body)


def _cap_round_body(run: _Run) -> tuple[str, str]:
    return "PASS", _test_cap_rounding(run)


def purchase_cap_rounding(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _cap_round_body)


def purchase_req_fx_memo(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _req_fx_body)


PURCHASE_EDIT_EXTRA_OPS = {
    "purchase_cap_and_red_inv": purchase_cap_and_red_inv,
    "purchase_cap_rounding": purchase_cap_rounding,
    "purchase_in_qm_update_more": purchase_in_qm_update_more,
    "purchase_req_fx_memo": purchase_req_fx_memo,
}


def purchase_edit_extra_cases() -> list[CaseSpec]:
    routes = (_CREATE, _GEN, _UPD, _VERIFY, _DELETE)
    return [
        CaseSpec(
            CASE_CAP_RED,
            "超订单容差上限（PU.bOverPO + fInExcess）与红字采购发票新增行（op=add）、归零核对",
            (), (Step("custom", sql_name="purchase_cap_and_red_inv", id_from="none"),),
            True, optional=True,
            tags=frozenset(("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival",
                            "new:purchase_in", "w:purchase_in", "new:purchase_invoice", "w:purchase_invoice", "stock")),
            routes=routes,
        ),
        CaseSpec(
            CASE_CAP_ROUND,
            "超订单到货关闭时，到货单两行的上限按舍入后的数量核对",
            (), (Step("custom", sql_name="purchase_cap_rounding", id_from="none"),),
            True, optional=True,
            tags=frozenset(("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival")),
            routes=routes, exclusive=True,
        ),
        CaseSpec(
            CASE_QM_UPD,
            "来料检验单（QM03）来源采购入库单修改：预演、加量、超剩余 409 与三处累计数归零",
            (), (Step("custom", sql_name="purchase_in_qm_update_more", id_from="none"),),
            True, optional=True,
            tags=frozenset(("w:qm_incoming_check", "new:purchase_in", "w:purchase_in", "stock")),
            routes=(_GEN, _UPD, _DELETE),
        ),
        CaseSpec(
            CASE_REQ_FX,
            "外币请购单修改：自建外币行改备注、改数量，币种与汇率不变",
            (), (Step("custom", sql_name="purchase_req_fx_memo", id_from="none"),),
            True, optional=True,
            tags=frozenset(("new:purchase_requisition", "w:purchase_requisition")),
            routes=(_CREATE, _UPD, _DELETE),
        ),
    ]
