"""销售链生单、修改与变更扩展用例实现体（红字发票修改、销售出库换仓与表体扩展项、生单覆写与扩展项复制，全部自建自删）。"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.account_values import tax_rate
from co.e2e.casespec import sale_edit_more_sql as q
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.stock_plus import _dec, _dispatch, _Fail, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot, so_line_sql

_UPDATE = "/v1/vouchers/update"
_LOAD = "/v1/vouchers/load"
_GEN = "/v1/vouchers/generate"
_NO_DATA = "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def expect_ok(status: int, payload: dict, what: str) -> None:
    if status != 200 or not payload.get("ok"):
        raise _Fail(f"{what}应 200 ok，实际 {_brief(status, payload)}")


def expect_err(status: int, payload: dict, want_status: int, want_code: str, what: str) -> None:
    if status != want_status or payload.get("code") != want_code:
        raise _Fail(f"{what}应 {want_status} {want_code}，实际 {_brief(status, payload)}")


def rows_of(run: _Run, query: str, count: int) -> list[list[str]]:
    return [c.split("|") for c in run.cells(query) if len(c.split("|")) == count]


def opt_is_true(run: _Run, sys_id: str, name: str) -> bool:
    return (run.cell(q.acc_opt_sql(sys_id, name)) or "").strip().lower() in ("true", "1")


def gen_doc(run: _Run, kind: str, src_id: int, lines: list[dict], extra: dict | None = None) -> int:
    body: dict = {"type": kind, "id": src_id, "lines": lines}
    if extra:
        body.update(extra)
    st, p = run.send(_GEN, body)
    expect_ok(st, p, f"生成 {kind}")
    doc = int(p["id"])
    run.drop(kind, doc)
    return doc


def verify_doc(run: _Run, kind: str, doc: int) -> None:
    st, p = run.send("/v1/vouchers/verify", {"type": kind, "id": doc, "action": "verify"})
    expect_ok(st, p, f"审核 {kind} {doc}")
    run.unverify(kind, doc)


def so_two_lines(run: _Run, parts: list[str], qty: int) -> tuple[int, list[str]]:
    """自建并审核 2 行销售订单（含税单价 100、账套缺省税率），返回 (SO ID, [iSOsID1, iSOsID2])。"""
    cus, st, dep, per, inv, _wh = parts
    head = {"cCusCode": cus, "cSTCode": st, "cDepCode": dep, "dDate": run.env.today}
    if per:
        head["cPersonCode"] = per
    line = {"cInvCode": inv, "iQuantity": qty, "iTaxUnitPrice": 100, "iTaxRate": tax_rate(run.env.bag)}
    st0, p0 = run.send("/v1/vouchers/create", {"type": "sale_order", "head": head, "lines": [dict(line), dict(line)]})
    expect_ok(st0, p0, "自建两行销售订单")
    so = int(p0["id"])
    run.drop("sale_order", so)
    verify_doc(run, "sale_order", so)
    lines = [row[0] for row in rows_of(run, q.so_lines_sql(str(so)), 1)]
    if len(lines) != 2:
        raise _Fail(f"订单 {so} 行数应为 2，实际 {len(lines)}")
    return so, lines


# ---- 红字销售发票（参照退货单）修改、无红出库保护、红出库 fSettleQty 与 VT 3 ----


def _red_inv_unlinked(run: _Run, ret: int, ret_l1: int, ret_l2: int, bout_id: int) -> int:
    rinv = gen_doc(run, "sale_invoice", ret, [{"source_line_id": ret_l1, "quantity": 2}],
                   {"head": {"cVouchType": "26", "dDate": run.env.today}, "source_type": "sale_return"})
    rinv_l1 = int(rows_of(run, q.inv_lines_sql(str(rinv)), 4)[0][0])
    req = {
        "type": "sale_invoice", "id": rinv, "head": {"cMemo": "DEMO-RED"},
        "lines": [{"op": "update", "line_id": rinv_l1, "iQuantity": 3, "iTaxUnitPrice": 120},
                  {"op": "add", "source_line_id": ret_l2, "iQuantity": 1}],
    }
    st_dry, p_dry = run.send(_UPDATE, {**req, "dry_run": True})
    expect_ok(st_dry, p_dry, "红字发票修改预演")
    before = rows_of(run, q.inv_lines_sql(str(rinv)), 4)
    if len(before) != 1 or _dec(before[0][1]) != Decimal("-2.00"):
        raise _Fail(f"红字发票预演不应改库：{before}")
    st_ok, p_ok = run.send(_UPDATE, req)
    expect_ok(st_ok, p_ok, "红字发票(26)增数量加行改价")
    got = rows_of(run, q.inv_lines_sql(str(rinv)), 4)
    if len(got) != 2 or _dec(got[0][1]) != Decimal("-3.00") or _dec(got[0][3]) != Decimal("-360.00") or _dec(got[1][1]) != Decimal("-1.00"):
        raise _Fail(f"红字发票(26)落库不符：{got}")
    links = rows_of(run, q.inv_out_links_sql(str(rinv)), 3)
    if any(r[1] != "0" for r in links):
        raise _Fail(f"无红出库时红字发票不应挂出库行：{links}")
    bout_rows = rows_of(run, q.out_lines_sql(str(bout_id)), 4)
    if any(_dec(r[3]) != Decimal("4.00") for r in bout_rows):
        raise _Fail(f"蓝字出库 fSettleQty 应保持 4.00：{bout_rows}")
    acc = run.pick(q.dl_acc_sql(str(ret_l1)), 3)
    if acc is None or _dec(acc[2]) != Decimal("-3.00"):
        raise _Fail(f"退货行累计开票应 -3.00，实际 {acc}")
    st_ov, p_ov = run.send(_UPDATE, {"type": "sale_invoice", "id": rinv, "lines": [{"op": "update", "line_id": rinv_l1, "iQuantity": 4}]})
    expect_err(st_ov, p_ov, 409, "state_mismatch", "红字发票超退货余量")
    return rinv


def _red_inv_linked_vt3(run: _Run, ret: int, ret_l1: int) -> int:
    rout = gen_doc(run, "sale_out", ret, [{"source_line_id": ret_l1, "quantity": 3}], {"source_type": "sale_return"})
    rout_l1 = rows_of(run, q.out_lines_sql(str(rout)), 4)[0][0]
    rinv = gen_doc(run, "sale_invoice", ret, [{"source_line_id": ret_l1, "quantity": 1}],
                   {"head": {"cVouchType": "27", "dDate": run.env.today}, "source_type": "sale_return"})
    rinv_l1 = int(rows_of(run, q.inv_lines_sql(str(rinv)), 4)[0][0])
    st_ok, p_ok = run.send(_UPDATE, {"type": "sale_invoice", "id": rinv, "lines": [{"op": "update", "line_id": rinv_l1, "iQuantity": 2, "iTaxUnitPrice": 115}]})
    expect_ok(st_ok, p_ok, "红字发票(27/VT3)改数量单价")
    got = rows_of(run, q.inv_lines_sql(str(rinv)), 4)
    if len(got) != 1 or _dec(got[0][1]) != Decimal("-2.00") or _dec(got[0][3]) != Decimal("-230.00"):
        raise _Fail(f"红字发票(27)落库不符：{got}")
    links = rows_of(run, q.inv_out_links_sql(str(rinv)), 3)
    if len(links) != 1 or links[0][1] != rout_l1:
        raise _Fail(f"红字发票(27)应关联红出库行 {rout_l1}，实际 {links}")
    rout_after = rows_of(run, q.out_lines_sql(str(rout)), 4)
    if _dec(rout_after[0][3]) != Decimal("-2.00"):
        raise _Fail(f"红字出库 fSettleQty 应同步为 -2.00，实际 {rout_after}")
    return rinv


def red_inv_update_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    wh = safe_lot(parts[5])
    so, so_lines = so_two_lines(run, parts, 4)
    dl = gen_doc(run, "dispatch", so, [
        {"source_line_id": int(so_lines[0]), "quantity": 4, "cWhCode": wh},
        {"source_line_id": int(so_lines[1]), "quantity": 4, "cWhCode": wh},
    ], {"head": {"dDate": run.env.today}})
    verify_doc(run, "dispatch", dl)
    dl_rows = rows_of(run, q.dl_lines_sql(str(dl)), 4)
    dl_l1, dl_l2 = int(dl_rows[0][0]), int(dl_rows[1][0])
    bout = gen_doc(run, "sale_out", dl, [{"source_line_id": dl_l1, "quantity": 4}, {"source_line_id": dl_l2, "quantity": 4}])
    verify_doc(run, "sale_out", bout)
    gen_doc(run, "sale_invoice", dl, [{"source_line_id": dl_l1, "quantity": 4}, {"source_line_id": dl_l2, "quantity": 4}],
            {"head": {"cVouchType": "26", "dDate": run.env.today}})
    ret = gen_doc(run, "sale_return", dl, [{"source_line_id": dl_l1, "quantity": 3}, {"source_line_id": dl_l2, "quantity": 2}],
                  {"head": {"dDate": run.env.today, "invoiced": True}})
    verify_doc(run, "sale_return", ret)
    ret_rows = rows_of(run, q.dl_lines_sql(str(ret)), 4)
    ret_l1, ret_l2 = int(ret_rows[0][0]), int(ret_rows[1][0])
    r26 = _red_inv_unlinked(run, ret, ret_l1, ret_l2, bout)
    run.settle(1)  # 删 r26 后再测挂红字出库的 VT 3 红字发票
    r27 = _red_inv_linked_vt3(run, ret, ret_l1)
    kp = run.pick(q.so_kp_money_sql(str(so)), 2)
    if kp is None or _dec(kp[0]) != Decimal("6.00") or _dec(kp[1]) != Decimal("570.00"):
        raise _Fail(f"订单累计开票应 6.00 / 570.00，实际 {kp}")
    return "PASS", f"红字发票 {r26}(26 无红出库保护+op=add) 与 {r27}(27/VT3 联动红出库 fSettleQty) 均通过"


# ---- 销售出库改仓库（按 ST.bCanModifySaleoutWh 选项）+ 表体扩展自定义项 cbdefineN ----


def _check_out_line_extra(run: _Run, out_id: int, out_line: int) -> str:
    col_row = run.pick(q.pick_out_cbdef_sql(), 1)
    if not col_row:
        return "无 cbdefine 文本列"
    col = col_row[0]
    req = {"type": "sale_out", "id": out_id, "lines": [{"op": "update", "line_id": out_line, col: "DEMO-EXTRA"}]}
    st_dry, p_dry = run.send(_UPDATE, {**req, "dry_run": True})
    expect_ok(st_dry, p_dry, "销售出库行扩展项预演")
    if (run.cell(q.out_cbdef_val_sql(str(out_line), col)) or "") == "DEMO-EXTRA":
        raise _Fail(f"销售出库行扩展项预演不应改库：{col}")
    st_ok, p_ok = run.send(_UPDATE, req)
    expect_ok(st_ok, p_ok, "销售出库行扩展项更新")
    if run.cell(q.out_cbdef_val_sql(str(out_line), col)) != "DEMO-EXTRA":
        raise _Fail(f"{col} 未写入 rdrecords32_extradefine")
    st_ld, p_ld = run.send(_LOAD, {"type": "sale_out", "id": out_id})
    expect_ok(st_ld, p_ld, "读取销售出库单")
    loaded_lines = p_ld.get("lines") or []
    if not loaded_lines or loaded_lines[0].get(col) != "DEMO-EXTRA":
        raise _Fail(f"vouchers/load 未带回 {col}：{loaded_lines}")
    st_bad, p_bad = run.send(_UPDATE, {"type": "sale_out", "id": out_id, "lines": [{"op": "update", "line_id": out_line, "cbdefine99": "X"}]})
    expect_err(st_bad, p_bad, 400, "bad_request", "不存在的 cbdefine99")
    return col


def out_wh_update_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    wh1, inv = safe_lot(parts[5]), safe_lot(parts[4])
    alt = run.pick(q.alt_wh_sql(wh1), 1)
    if alt is None:
        return "N/A", "账套没有第二个非货位管理仓库"
    wh2 = alt[0]
    so = _sale_order(run, parts, 3)
    dl, line = _dispatch(run, so, wh1, 2, "")
    out_id = gen_doc(run, "sale_out", dl, [{"source_line_id": int(line), "quantity": 2}])
    out_line = int(rows_of(run, q.out_lines_sql(str(out_id)), 4)[0][0])
    allow_wh = opt_is_true(run, "ST", "bCanModifySaleoutWh")
    if allow_wh:
        f1_0 = _dec(run.cell(q.stock_fout_sql(wh1, inv)) or "0")
        f2_0 = _dec(run.cell(q.stock_fout_sql(wh2, inv)) or "0")
        st_dry, p_dry = run.send(_UPDATE, {"type": "sale_out", "id": out_id, "head": {"cWhCode": wh2}, "dry_run": True})
        expect_ok(st_dry, p_dry, "销售出库改仓库预演")
        st_ok, p_ok = run.send(_UPDATE, {"type": "sale_out", "id": out_id, "head": {"cWhCode": wh2}})
        expect_ok(st_ok, p_ok, "销售出库改仓库")
        got = run.pick(q.out_head_sql(str(out_id)), 4)
        if got is None or got[0] != wh2:
            raise _Fail(f"出库单仓库应为 {wh2}，实际 {got}")
        if _dec(run.cell(q.stock_fout_sql(wh1, inv)) or "0") != f1_0 - Decimal("2") or _dec(run.cell(q.stock_fout_sql(wh2, inv)) or "0") != f2_0 + Decimal("2"):
            raise _Fail("换仓后 CurrentStock.fOutQuantity 变动不符")
        st_bad, p_bad = run.send(_UPDATE, {"type": "sale_out", "id": out_id, "head": {"cWhCode": "NO_SUCH_WH_999"}})
        expect_err(st_bad, p_bad, 400, "bad_request", "不存在仓库")
        wh_note = f"bCanModifySaleoutWh=True 改仓 {wh1}→{wh2} 成功"
    else:
        st_no, p_no = run.send(_UPDATE, {"type": "sale_out", "id": out_id, "head": {"cWhCode": wh2}})
        expect_err(st_no, p_no, 409, "state_mismatch", "bCanModifySaleoutWh 关闭改仓")
        if "bCanModifySaleoutWh" not in str(p_no.get("message") or ""):
            raise _Fail(f"拒绝消息应含 bCanModifySaleoutWh：{p_no}")
        got = run.pick(q.out_head_sql(str(out_id)), 4)
        if got is None or got[0] != wh1:
            raise _Fail(f"拒绝改仓后仓库应保持 {wh1}，实际 {got}")
        wh_note = "bCanModifySaleoutWh=False 拒改仓 409"
    st_inv, p_inv = run.send(_UPDATE, {"type": "sale_out", "id": out_id, "lines": [{"op": "update", "line_id": out_line, "cInvCode": inv}]})
    expect_err(st_inv, p_inv, 400, "bad_request", "销售出库换存货")
    extra_col = _check_out_line_extra(run, out_id, out_line)
    return "PASS", f"销售出库 {out_id}：{wh_note}，换存货 400，行扩展项({extra_col}) 写入回读通过"


# ---- 生单覆价、销售出库表头覆写（含日期/数值自定义项）、参照发货单自动复制并支持覆写 cbdefineN ----


def _pick_common_cbdef_cols(run: _Run) -> tuple[str, str]:
    rows = rows_of(run, q.pick_common_cbdef_sql(), 2)
    text_col = next((r[0] for r in rows if r[1] in ("nvarchar", "varchar")), "")
    num_col = next((r[0] for r in rows if r[1] in ("float", "decimal", "numeric", "money")), "")
    return text_col, num_col


def _pick_out_head_typed_cdefs(run: _Run) -> tuple[str, str]:
    rows = rows_of(run, q.pick_out_head_cdef_sql(), 2)
    date_col = next((r[0] for r in rows if r[1] in ("datetime", "smalldatetime", "date", "datetime2")), "")
    num_col = next((r[0] for r in rows if r[1] in ("float", "real", "decimal", "numeric", "money")), "")
    return date_col, num_col


def _check_out_head_typed_bad(run: _Run, dl: int, dl_line: int, date_col: str, num_col: str) -> None:
    if date_col:
        st, p = run.send(_GEN, {"type": "sale_out", "id": dl, "head": {date_col: "not-a-date"}, "lines": [{"source_line_id": dl_line, "quantity": 1}]})
        expect_err(st, p, 400, "bad_request", f"非法日期 {date_col}")
    if num_col:
        st, p = run.send(_GEN, {"type": "sale_out", "id": dl, "head": {num_col: "not-a-number"}, "lines": [{"source_line_id": dl_line, "quantity": 1}]})
        expect_err(st, p, 400, "bad_request", f"非法数值 {num_col}")


def _verify_out_head_typed(run: _Run, out1: int, date_col: str, num_col: str) -> str:
    got = run.pick(q.out_head_sql(str(out1)), 4)
    if got is None or got[1] != "DEMO-OUT-HEAD" or got[2] != "DEMO-001" or got[3] != run.env.today:
        raise _Fail(f"销售出库生单表头未落库：{got}")
    parts = ["cdefine1"]
    if date_col:
        val = (run.cell(q.out_head_cdef_val_sql(str(out1), date_col, True)) or "").strip()
        if val != run.env.today:
            raise _Fail(f"销售出库日期自定义项 {date_col} 应为 {run.env.today}，实际 {val}")
        parts.append(date_col)
    if num_col:
        val = (run.cell(q.out_head_cdef_val_sql(str(out1), num_col, False)) or "").strip()
        if _dec(val or "0") != Decimal("7.50"):
            raise _Fail(f"销售出库数值自定义项 {num_col} 应为 7.50，实际 {val}")
        parts.append(num_col)
    return "+".join(parts)


def _check_gen_copy_extras(run: _Run, dl: int, dl_line: int, out1: int, cols: tuple[str, str]) -> str:
    text_col, num_col = cols
    if not text_col:
        return "无共有 cbdefine 文本列"
    o1_line = rows_of(run, q.out_lines_sql(str(out1)), 4)[0][0]
    if run.cell(q.out_cbdef_val_sql(o1_line, text_col)) != "DEMO-COPY":
        raise _Fail(f"未自动复制 {text_col} 到出库行 {o1_line}")
    if num_col and _dec(run.cell(q.out_cbdef_val_sql(o1_line, num_col)) or "0") != Decimal("7.50"):
        raise _Fail(f"未自动复制数值列 {num_col}")
    st_ld, p_ld = run.send(_LOAD, {"type": "sale_out", "id": out1})
    expect_ok(st_ld, p_ld, "读取生单销售出库")
    if (p_ld.get("lines") or [{}])[0].get(text_col) != "DEMO-COPY":
        raise _Fail(f"vouchers/load 未返回 {text_col}")
    out2 = gen_doc(run, "sale_out", dl, [{"source_line_id": dl_line, "quantity": 1, text_col: "DEMO-OVR"}])
    o2_line = rows_of(run, q.out_lines_sql(str(out2)), 4)[0][0]
    if run.cell(q.out_cbdef_val_sql(o2_line, text_col)) != "DEMO-OVR":
        raise _Fail(f"显式覆写 {text_col} 未生效")
    if num_col and _dec(run.cell(q.out_cbdef_val_sql(o2_line, num_col)) or "0") != Decimal("7.50"):
        raise _Fail(f"覆写文本列时未保留复制的数值列 {num_col}")
    st_bad, p_bad = run.send(_GEN, {"type": "sale_out", "id": dl, "lines": [{"source_line_id": dl_line, "quantity": 1, "cbdefine99": "X"}]})
    expect_err(st_bad, p_bad, 400, "bad_request", "生单不存在的 cbdefine99")
    return f"{text_col}{'+' + num_col if num_col else ''}"


def gen_overrides_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    wh = safe_lot(parts[5])
    so = _sale_order(run, parts, 4)
    so_line = int(run.cell(so_line_sql(str(so))))
    text_col, num_col = _pick_common_cbdef_cols(run)
    dl_line_req: dict = {"source_line_id": so_line, "quantity": 4, "cWhCode": wh, "iTaxUnitPrice": 135}
    if text_col:
        dl_line_req[text_col] = "DEMO-COPY"
    if num_col:
        dl_line_req[num_col] = 7.5
    gen_dl = {"type": "dispatch", "id": so, "head": {"dDate": run.env.today}, "lines": [dl_line_req]}
    st_badp, p_badp = run.send(_GEN, {"type": "dispatch", "id": so, "lines": [{"source_line_id": so_line, "quantity": 1, "cWhCode": wh, "iTaxUnitPrice": -1}]})
    expect_err(st_badp, p_badp, 400, "bad_request", "发货单生单负单价")
    st_d1, p_d1 = run.send(_GEN, {**gen_dl, "dry_run": True})
    expect_ok(st_d1, p_d1, "发货单生单改价预演")
    dl = gen_doc(run, "dispatch", so, gen_dl["lines"], {"head": gen_dl["head"]})
    rows = rows_of(run, q.dl_lines_sql(str(dl)), 4)
    if len(rows) != 1 or _dec(rows[0][2]) != Decimal("135.00") or _dec(rows[0][3]) != Decimal("540.00"):
        raise _Fail(f"发货单生单覆盖单价不符：{rows}")
    verify_doc(run, "dispatch", dl)
    dl_line = int(rows[0][0])
    h_date, h_num = _pick_out_head_typed_cdefs(run)
    _check_out_head_typed_bad(run, dl, dl_line, h_date, h_num)
    out_head: dict = {"dDate": run.env.today, "cMemo": "DEMO-OUT-HEAD", "cDefine1": "DEMO-001"}
    if h_date:
        out_head[h_date] = run.env.today
    if h_num:
        out_head[h_num] = "7.50"
    st_d2, p_d2 = run.send(_GEN, {"type": "sale_out", "id": dl, "head": out_head, "lines": [{"source_line_id": dl_line, "quantity": 2}], "dry_run": True})
    expect_ok(st_d2, p_d2, "销售出库生单带表头预演")
    if run.cell(q.out_count_for_dl_sql(str(dl))) != "0":
        raise _Fail("销售出库生单预演不应建出库单")
    out1 = gen_doc(run, "sale_out", dl, [{"source_line_id": dl_line, "quantity": 2}], {"head": out_head})
    head_note = _verify_out_head_typed(run, out1, h_date, h_num)
    copy_note = _check_gen_copy_extras(run, dl, dl_line, out1, (text_col, num_col))
    st_badh, p_badh = run.send(_GEN, {"type": "sale_out", "id": dl, "head": {"cWhCode": wh}})
    expect_err(st_badh, p_badh, 400, "bad_request", "销售出库生单非法表头")
    return "PASS", f"发货单 {dl} 覆价 135、销售出库 {out1} 表头覆写({head_note})与扩展项复制({copy_note})均通过"
