"""销售链生单、修改与变更扩展的端到端用例（全部自建自删）。

- dispatch-change-price：已审核发货单变更单价/折扣/税率/部门业务员/扩展自定义项，已关闭行拒改表头税率，已开票行拒改价/税率/协议。
- sale-sourced-qty-up：未审核发货单（按 SA.bOverOrder）、退货单（含立账）、蓝字发票（含出库关联 / fSettleQty / 跨来源拒绝）增数量加行改价。
- sale-invoice-red-update：红字发票(26)无红出库保护 + op=add，红字发票(27/VT3)联动红字出库 fSettleQty。
- sale-out-wh-update：参照发货单的销售出库单按 ST.bCanModifySaleoutWh 换仓，以及行表体扩展自定义项 cbdefineN 更新。
- sale-gen-overrides：参照订单生发货单覆价；参照发货单生销售出库单覆写表头（含日期/数值自定义项）并自动复制/覆写 cbdefineN。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from co.e2e.account_values import other_tax_rate, tax_rate
from co.e2e.casespec import sale_edit_more_sql as q
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_edit_more_body import (
    _NO_DATA,
    expect_err,
    expect_ok,
    gen_doc,
    gen_overrides_body,
    opt_is_true,
    out_wh_update_body,
    red_inv_update_body,
    rows_of,
    so_two_lines,
    verify_doc,
)
from co.e2e.casespec.sale_out_invoiced_defines import (
    dry_sale_out_invoiced_defines_body,
    sale_out_invoiced_defines_body,
)
from co.e2e.casespec.stock_plus import _SALE_ROUTES, _SALE_TAGS, _dec, _dispatch, _Fail, _guard, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import safe_lot

_CHANGE = "/v1/vouchers/change"
_UPDATE = "/v1/vouchers/update"
_LOAD = "/v1/vouchers/load"


# ---- 1. 已审核发货单变更（价格/折扣/税率/部门业务员/扩展自定义项/已关闭行与已开票防护）----


def _price_rules(run: _Run, dl: int, line_id: int, inv: str) -> None:
    rate, other = tax_rate(run.env.bag), other_tax_rate(run.env.bag)
    for bad, label in (
        ({"lines": [{"op": "update", "line_id": line_id, "iTaxUnitPrice": 110, "iUnitPrice": 90}]}, "双单价冲突"),
        ({"lines": [{"op": "update", "line_id": line_id, "iTaxUnitPrice": 110, "iDiscount": 5}]}, "单价与折扣额冲突"),
        ({"head": {"iTaxRate": other}, "lines": [{"op": "update", "line_id": line_id, "iTaxRate": rate}]}, "表头与行税率不一致"),
        ({"lines": [{"op": "update", "line_id": line_id, "cInvCode": inv}]}, "发货单变更换存货"),
    ):
        st, p = run.send(_CHANGE, {"type": "dispatch", "id": dl, **bad})
        expect_err(st, p, 400, "bad_request", label)
    st_tr, p_tr = run.send(_CHANGE, {"type": "dispatch", "id": dl, "head": {"iTaxRate": other}})
    expect_ok(st_tr, p_tr, "表头税率级联变更")
    st_kl, p_kl = run.send(_CHANGE, {"type": "dispatch", "id": dl, "lines": [{"op": "update", "line_id": line_id, "iQuotedPrice": 100, "kl": 80}]})
    expect_ok(st_kl, p_kl, "报价与扣率变更")
    got = run.pick(q.disp_price_sql(str(dl)), 8)
    if got is None or _dec(got[0]) != Decimal("80.00") or _dec(got[1]) != Decimal("320.00") or got[2] != "1":
        raise _Fail(f"报价+扣率变更后应 80 / 320，实际 {got}")


def _closed_line_tax_refusal(run: _Run, dl: int, line_id: int) -> None:
    if run.cell(q.set_dl_line_closer_sql(str(line_id))) != "1":
        raise _Fail(f"标记发货行 {line_id} 已关闭失败")
    try:
        st, p = run.send(_CHANGE, {"type": "dispatch", "id": dl, "head": {"iTaxRate": tax_rate(run.env.bag)}})
        expect_err(st, p, 409, "state_mismatch", "存在已关闭行时变更表头税率")
        if "已关闭" not in str(p.get("message") or ""):
            raise _Fail(f"已关闭行拒绝文案不符：{p}")
        got = run.pick(q.disp_rate_sum_sql(str(dl)), 2)
        kept = other_tax_rate(run.env.bag)
        if got is None or _dec(got[0]) != Decimal(kept) or _dec(got[1]) != Decimal("320.00"):
            raise _Fail(f"已关闭行拒绝后税率/金额应保持 {kept} / 320，实际 {got}")
    finally:
        run.cell(q.clear_dl_line_closer_sql(str(line_id)))


def _invoiced_refusal(run: _Run, dl: int, line_id: int) -> None:
    gen_doc(run, "sale_invoice", dl, [{"source_line_id": line_id, "quantity": 1}], {"head": {"cVouchType": "26", "dDate": run.env.today}})
    st_p, p_p = run.send(_CHANGE, {"type": "dispatch", "id": dl, "lines": [{"op": "update", "line_id": line_id, "iTaxUnitPrice": 95}]})
    expect_err(st_p, p_p, 409, "state_mismatch", "已开票发货行改单价")
    if "已开票，不能改单价" not in str(p_p.get("message") or ""):
        raise _Fail(f"已开票发货行拒绝文案不符：{p_p}")
    st_t, p_t = run.send(_CHANGE, {"type": "dispatch", "id": dl, "head": {"iTaxRate": tax_rate(run.env.bag)}})
    expect_err(st_t, p_t, 409, "state_mismatch", "已开票发货单改表头税率")
    plan = run.pick(q.pick_plan_sql(), 1)
    if plan:
        st_g, p_g = run.send(_CHANGE, {"type": "dispatch", "id": dl, "head": {"cGatheringPlan": plan[0]}})
        expect_err(st_g, p_g, 409, "state_mismatch", "已有发票发货单改协议")
    st_m, p_m = run.send(_CHANGE, {"type": "dispatch", "id": dl, "head": {"cMemo": "DEMO-MEMO"}})
    expect_ok(st_m, p_m, "已开票发货单改备注")


def _dispatch_change_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 4)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), 4, "")
    _sale_out(run, dl, line, [(4, "", "")])
    head: dict = {}
    alt = run.pick(q.alt_dep_per_sql(parts[2]), 2)
    if alt:
        head["cDepCode"], head["cPersonCode"] = alt[0], alt[1]
    hdef_row = run.pick(q.pick_hdefine_sql(), 1)
    hdef = hdef_row[0] if hdef_row else ""
    if hdef:
        head[hdef] = "DEMO-HDEF"
    req = {"type": "dispatch", "id": dl, "head": head, "lines": [{"op": "update", "line_id": int(line), "iTaxUnitPrice": 120}], "reason": "DEMO-CHANGE"}
    st_dry, p_dry = run.send(_CHANGE, {**req, "dry_run": True})
    expect_ok(st_dry, p_dry, "发货单变更改价预演")
    before = run.pick(q.disp_price_sql(str(dl)), 8)
    if before is None or _dec(before[0]) != Decimal("1.00"):
        raise _Fail(f"预演不应改库，当前单价={before}")
    st_ok, p_ok = run.send(_CHANGE, req)
    expect_ok(st_ok, p_ok, "发货单变更改价")
    after = run.pick(q.disp_price_sql(str(dl)), 8)
    if after is None or _dec(after[0]) != Decimal("120.00") or _dec(after[1]) != Decimal("480.00") or after[2:5] != ["1", "1", "1"]:
        raise _Fail(f"变更后状态不符：{after}")
    if alt and (after[5] != alt[0] or after[6] != alt[1]):
        raise _Fail(f"部门/业务员未写入：{after[5:7]} vs {alt}")
    if hdef and run.cell(q.hdefine_val_sql(str(dl), hdef)) != "DEMO-HDEF":
        raise _Fail(f"{hdef} 未写入")
    fh = run.pick(q.so_fh_money_sql(str(so)), 2)
    if fh is None or _dec(fh[1]) != Decimal("480.00"):
        raise _Fail(f"订单累计发货金额应 480.00，实际 {fh}")
    _price_rules(run, dl, int(line), parts[4])
    _closed_line_tax_refusal(run, dl, int(line))
    _invoiced_refusal(run, dl, int(line))
    return "PASS", f"发货单 {dl} 变更单价 1→120、扣率/税率级联、{hdef or '无扩展列'}、已关闭行与已开票拒改价 409 均通过"


# ---- 2. 未审核生单增数量、加行、改价与出库关联核对 ----


def _dispatch_qty_up_part(run: _Run, so: int, so_lines: list[str], wh: str) -> tuple[int, int, int, str]:
    dl_u = gen_doc(run, "dispatch", so, [{"source_line_id": int(so_lines[0]), "quantity": 2, "cWhCode": wh}], {"head": {"dDate": run.env.today}})
    u_line = int(rows_of(run, q.dl_lines_sql(str(dl_u)), 4)[0][0])
    req = {"type": "dispatch", "id": dl_u, "lines": [
        {"op": "update", "line_id": u_line, "iQuantity": 4, "iTaxUnitPrice": 110},
        {"op": "add", "source_line_id": int(so_lines[1]), "iQuantity": 4, "cWhCode": wh},
    ]}
    st_dry, p_dry = run.send(_UPDATE, {**req, "dry_run": True})
    expect_ok(st_dry, p_dry, "发货单增数量预演")
    if len(rows_of(run, q.dl_lines_sql(str(dl_u)), 4)) != 1:
        raise _Fail("发货单预演不应新增行")
    st_up, p_up = run.send(_UPDATE, req)
    expect_ok(st_up, p_up, "发货单增数量加行改价")
    fh = run.pick(q.so_fh_money_sql(str(so)), 2)
    if fh is None or _dec(fh[0]) != Decimal("8.00") or _dec(fh[1]) != Decimal("840.00"):
        raise _Fail(f"发货单改后订单累计应 8 / 840，实际 {fh}")
    if opt_is_true(run, "SA", "bOverOrder"):
        st_ov, p_ov = run.send(_UPDATE, {"type": "dispatch", "id": dl_u, "lines": [{"op": "update", "line_id": u_line, "iQuantity": 6}]})
        expect_err(st_ov, p_ov, 409, "state_mismatch", "bOverOrder=True 超订单余量")
        opt_note = "bOverOrder=True 拦超发 409"
    else:
        st_ov, p_ov = run.send(_UPDATE, {"type": "dispatch", "id": dl_u, "lines": [{"op": "update", "line_id": u_line, "iQuantity": 6}]})
        expect_ok(st_ov, p_ov, "bOverOrder=False 允许超订单数量")
        st_bk, p_bk = run.send(_UPDATE, {"type": "dispatch", "id": dl_u, "lines": [{"op": "update", "line_id": u_line, "iQuantity": 4}]})
        expect_ok(st_bk, p_bk, "恢复发货单数量至 4")
        opt_note = "bOverOrder=False 允许超发"
    verify_doc(run, "dispatch", dl_u)
    dl_rows = rows_of(run, q.dl_lines_sql(str(dl_u)), 4)
    return dl_u, int(dl_rows[0][0]), int(dl_rows[1][0]), opt_note


def _return_qty_up_part(run: _Run, so: int, dl_u: int, dl_l1: int, dl_l2: int) -> None:
    ret = gen_doc(run, "sale_return", dl_u, [{"source_line_id": dl_l1, "quantity": 1}], {"head": {"dDate": run.env.today, "invoiced": False}})
    ret_l1 = int(rows_of(run, q.dl_lines_sql(str(ret)), 4)[0][0])
    plan = run.pick(q.pick_plan_sql(), 1)
    head = {"cGatheringPlan": plan[0]} if plan else {}
    req = {"type": "sale_return", "id": ret, "head": head, "lines": [
        {"op": "update", "line_id": ret_l1, "iQuantity": 2, "iTaxUnitPrice": 120},
        {"op": "add", "source_line_id": dl_l2, "iQuantity": 1},
    ]}
    st_dry, p_dry = run.send(_UPDATE, {**req, "dry_run": True})
    expect_ok(st_dry, p_dry, "退货单修改预演")
    if len(rows_of(run, q.dl_lines_sql(str(ret)), 4)) != 1:
        raise _Fail("退货单预演不应改库")
    st_r, p_r = run.send(_UPDATE, req)
    expect_ok(st_r, p_r, "退货单增数量加行改价")
    got = rows_of(run, q.dl_lines_sql(str(ret)), 4)
    if len(got) != 2 or _dec(got[0][1]) != Decimal("-2.00") or _dec(got[0][3]) != Decimal("-240.00") or _dec(got[1][1]) != Decimal("-1.00"):
        raise _Fail(f"退货单落库不符：{got}")
    fh = run.pick(q.so_fh_money_sql(str(so)), 2)
    if fh is None or _dec(fh[0]) != Decimal("5.00") or _dec(fh[1]) != Decimal("500.00"):
        raise _Fail(f"退货单改后订单累计应 5 / 500，实际 {fh}")
    if plan:
        cr = run.pick(q.dl_credit_sql(str(ret)), 2)
        if cr is None or cr[0] != "1" or cr[1] != plan[0]:
            raise _Fail(f"退货单改协议后应重算立账：{cr}")
    st_ro, p_ro = run.send(_UPDATE, {"type": "sale_return", "id": ret, "lines": [{"op": "update", "line_id": ret_l1, "iQuantity": 5}]})
    expect_err(st_ro, p_ro, 409, "state_mismatch", "退货单超可退余量")
    run.settle(1)  # 删除退货单并确认发货单/订单累计完全还原
    fh_back = run.pick(q.so_fh_money_sql(str(so)), 2)
    if fh_back is None or _dec(fh_back[0]) != Decimal("8.00") or _dec(fh_back[1]) != Decimal("840.00"):
        raise _Fail(f"删除退货单后订单累计应回到 8 / 840，实际 {fh_back}")


def _invoice_qty_up_part(
    run: _Run, so_info: tuple[int, list[str], str], dl_info: tuple[int, int, int]
) -> int:
    so, so_lines, wh = so_info
    dl_u, dl_l1, dl_l2 = dl_info
    out_id = gen_doc(run, "sale_out", dl_u, [{"source_line_id": dl_l1, "quantity": 3}, {"source_line_id": dl_l2, "quantity": 3}])
    out_rows = rows_of(run, q.out_lines_sql(str(out_id)), 4)
    out_l1, out_l2 = out_rows[0][0], out_rows[1][0]
    inv = gen_doc(run, "sale_invoice", dl_u, [{"source_line_id": dl_l1, "quantity": 1}], {"head": {"cVouchType": "26", "dDate": run.env.today}})
    inv_l1 = int(rows_of(run, q.inv_lines_sql(str(inv)), 4)[0][0])
    req = {"type": "sale_invoice", "id": inv, "lines": [
        {"op": "update", "line_id": inv_l1, "iQuantity": 2, "iSum": 250},
        {"op": "add", "source_line_id": dl_l2, "iQuantity": 2},
    ]}
    st_dry, p_dry = run.send(_UPDATE, {**req, "dry_run": True})
    expect_ok(st_dry, p_dry, "蓝字发票修改预演")
    if len(rows_of(run, q.inv_lines_sql(str(inv)), 4)) != 1:
        raise _Fail("蓝字发票预演不应改库")
    st_i, p_i = run.send(_UPDATE, req)
    expect_ok(st_i, p_i, "蓝字发票增数量加行改价税合计")
    got = rows_of(run, q.inv_lines_sql(str(inv)), 4)
    if len(got) != 2 or _dec(got[0][1]) != Decimal("2.00") or _dec(got[0][3]) != Decimal("250.00") or _dec(got[1][1]) != Decimal("2.00"):
        raise _Fail(f"蓝字发票落库不符：{got}")
    links = rows_of(run, q.inv_out_links_sql(str(inv)), 3)
    if [r[1] for r in links] != [out_l1, out_l2]:
        raise _Fail(f"蓝字发票应关联出库行 {[out_l1, out_l2]}，实际 {links}")
    out_after = rows_of(run, q.out_lines_sql(str(out_id)), 4)
    if [_dec(r[3]) for r in out_after] != [Decimal("2.00"), Decimal("2.00")]:
        raise _Fail(f"蓝字出库 fSettleQty 应为 [2, 2]，实际 {out_after}")
    kp = run.pick(q.so_kp_money_sql(str(so)), 2)
    if kp is None or _dec(kp[0]) != Decimal("4.00") or _dec(kp[1]) != Decimal("450.00"):
        raise _Fail(f"订单累计开票应 4 / 450，实际 {kp}")
    st_io, p_io = run.send(_UPDATE, {"type": "sale_invoice", "id": inv, "lines": [{"op": "update", "line_id": inv_l1, "iQuantity": 5}]})
    expect_err(st_io, p_io, 409, "state_mismatch", "蓝字发票超可开票余量")
    st_vt, p_vt = run.send(_UPDATE, {"type": "sale_invoice", "id": inv, "head": {"cVouchType": "27"}})
    expect_err(st_vt, p_vt, 400, "bad_request", "发票改类型")
    dl_other = gen_doc(run, "dispatch", so, [{"source_line_id": int(so_lines[0]), "quantity": 1, "cWhCode": wh}], {"head": {"dDate": run.env.today}})
    verify_doc(run, "dispatch", dl_other)
    other_l1 = int(rows_of(run, q.dl_lines_sql(str(dl_other)), 4)[0][0])
    st_x, p_x = run.send(_UPDATE, {"type": "sale_invoice", "id": inv, "lines": [{"op": "add", "source_line_id": other_l1, "iQuantity": 1}]})
    expect_err(st_x, p_x, 400, "bad_request", "发票跨来源发货单加行")
    return inv


def _sourced_qty_up_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    wh = safe_lot(parts[5])
    so, so_lines = so_two_lines(run, parts, 5)
    dl_u, dl_l1, dl_l2, opt_note = _dispatch_qty_up_part(run, so, so_lines, wh)
    _return_qty_up_part(run, so, dl_u, dl_l1, dl_l2)
    inv = _invoice_qty_up_part(run, (so, so_lines, wh), (dl_u, dl_l1, dl_l2))
    return "PASS", f"发货单 {dl_u}({opt_note})、退货单与蓝字发票 {inv}(出库关联+fSettleQty+跨来源拒 400) 均通过"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)
    return run


SALE_EDIT_MORE_OPS: dict[str, Callable[[Env, CaseSpec, Step], tuple[str, str]]] = {
    "sale_dispatch_change_price": _op(_dispatch_change_body),
    "sale_sourced_qty_up": _op(_sourced_qty_up_body),
    "sale_invoice_red_update": _op(red_inv_update_body),
    "sale_out_wh_update": _op(out_wh_update_body),
    "sale_gen_overrides": _op(gen_overrides_body),
    "sale_out_invoiced_defines": _op(sale_out_invoiced_defines_body),
    "dry_sale_out_invoiced_defines": _op(dry_sale_out_invoiced_defines_body),
}


_EDIT_MORE_ROUTES = (*_SALE_ROUTES, _CHANGE, _UPDATE, _LOAD)


def _case(name: str, title: str, op_name: str) -> CaseSpec:
    return CaseSpec(
        name,
        title,
        (),
        (Step("custom", sql_name=op_name, id_from="none"),),
        True,
        tags=_SALE_TAGS,
        routes=_EDIT_MORE_ROUTES,
    )


def sale_edit_more_cases() -> list[CaseSpec]:
    return [
        _case("dispatch-change-price", "已审核发货单变更单价/折扣/税率/部门业务员/扩展项及已关闭行与已开票拒改价", "sale_dispatch_change_price"),
        _case("sale-sourced-qty-up", "未审核发货单/退货单/蓝字发票增数量、加行、改价与出库关联核对", "sale_sourced_qty_up"),
        _case("sale-invoice-red-update", "参照退货单的红字发票(26/27)修改、加行与红字出库关联核对", "sale_invoice_red_update"),
        _case("sale-out-wh-update", "参照发货单的销售出库单按选项换仓与行扩展自定义项更新", "sale_out_wh_update"),
        _case("sale-gen-overrides", "参照生单覆价、销售出库表头覆写与行扩展自定义项复制/覆写", "sale_gen_overrides"),
        _case(
            "sale-out-invoiced-defines",
            "未审核且已有下游销售发票的销售出库单仅改表头自定义项放行，非自定义项/改量/reverify/删除与已审核均 409",
            "sale_out_invoiced_defines",
        ),
        _case(
            "dry-sale-out-invoiced-defines",
            "未审核且已有下游销售发票的销售出库单预演仅改表头自定义项回滚且 docs 带新值",
            "dry_sale_out_invoiced_defines",
        ),
    ]
