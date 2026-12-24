"""AR/AP 来源凭证原地修改、外币/红字/混行/9P 制单、AP 重做、坏账外币 9G 拒绝与总账部分冲销/重复结转的端到端用例。

步骤 kind 为 "custom"，ARAP_GL_EDIT_OPS 并入 ops_run；SQL 见 arap_gl_edit_sql 与 arap_gl_edit_mixed_sql。
"""

from __future__ import annotations

from co.e2e.casespec import arap_gl_edit_sql as q
from co.e2e.casespec import arap_zd_engine_sql as zq
from co.e2e.casespec import bad_debt_sql as bq
from co.e2e.casespec.arap_gl_edit_mixed import body_mixed_sign_sale, run_cloned_mixed_ap, run_cloned_red_sale
from co.e2e.casespec.gl_transfer import last_day
from co.e2e.casespec.gl_voucher_sql import GlKey
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.tier2 import tier2_refused

_GL_LOAD = "/v1/gl/vouchers/load"
_GL_UPDATE = "/v1/gl/vouchers/update"
_GL_REVERSE = "/v1/gl/vouchers/reverse"
_GL_VOID = "/v1/gl/vouchers/void"
_GL_DELETE = "/v1/gl/vouchers/delete"
_GL_FX = "/v1/gl/transfer/fx"
_ARAP_VOUCHER = "/v1/arap/voucher"
_ARAP_DROP = "/v1/arap/voucher/delete"
_ARAP_REDO = "/v1/arap/voucher/redo"
_PROC_VOUCHER = "/v1/arap/process/voucher"
_PROC_CANCEL = "/v1/arap/process/cancel"
_BAD_DEBT = "/v1/arap/bad_debt"
_VERIFY = "/v1/vouchers/verify"
_LINE_KEYS = ("dept", "person", "customer", "supplier", "item_class", "item", "settle", "doc_no", "doc_date", "currency")


def _expect_err(run: _Run, route: str, body: dict, want: tuple[int, str], what: str) -> dict:
    status, code = want
    st, got = run.send(route, body)
    if st != status or got.get("code") != code:
        raise _Fail(f"{what}应返回 {status} {code}，实际 {st} {got.get('code')} ({got.get('message')})")
    return got


def _update_lines(raw_lines: list[dict], prefix: str) -> list[dict]:
    lines: list[dict] = []
    for idx, ln in enumerate(raw_lines):
        dg = str(ln.get("digest") or "")
        item: dict = {
            "account": ln["account"],
            "digest": (prefix + dg)[:120] if idx == 0 else dg,
            "debit": ln["debit"],
            "credit": ln["credit"],
        }
        for key in _LINE_KEYS:
            if ln.get(key):
                item[key] = ln[key]
        if ln.get("rate"):
            item["rate"] = ln["rate"]
        if ln.get("debit_fc"):
            item["fc"] = ln["debit_fc"]
        elif ln.get("credit_fc"):
            item["fc"] = ln["credit_fc"]
        if ln.get("qty"):
            item["qty"] = ln["qty"]
        if ln.get("cash_flow"):
            item["cash_flow"] = ln["cash_flow"]
        lines.append(item)
    return lines


def _bump_locked(orig_lines: list[dict], locked_idx: int) -> list[dict]:
    """把 bvalueedit=0 锁定行的借或贷方金额加 0.01，并在异侧第一行同步加 0.01 保持借贷平衡，验证锁定拒绝。"""
    bumped = [dict(ln) for ln in orig_lines]
    side = "debit" if float(bumped[locked_idx]["debit"]) != 0 else "credit"
    other = "credit" if side == "debit" else "debit"
    bumped[locked_idx][side] = round(float(bumped[locked_idx][side]) + 0.01, 2)
    for idx, ln in enumerate(bumped):
        if idx != locked_idx and float(ln[other]) != 0:
            ln[other] = round(float(ln[other]) + 0.01, 2)
            break
    return bumped


def _body_gl_update_arap(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    cell = run.cell(q.arap_gl_pick_sql(year))
    if "|" not in cell:
        return "N/A", "账套挑不到含 bvalueedit=0 受控行的未审核未记账 AR/AP 凭证"
    per_s, sign, no_s, out_sys, out_no = cell.split("|", 4)
    key = GlKey(int(per_s), sign, int(no_s))
    loaded = run.ok(_GL_LOAD, {"period": key.period, "sign": key.sign, "no": key.no}, "读取 AR/AP 凭证")
    v = loaded["voucher"]
    head = {"sign": v["sign"], "date": v["date"], "attachments": v.get("attachments", 0)}
    orig_lines = _update_lines(loaded["lines"], "")
    new_lines = _update_lines(loaded["lines"], "[改]")
    req = {"period": key.period, "sign": key.sign, "no": key.no, "head": head}
    dry = run.ok(_GL_UPDATE, {**req, "lines": new_lines, "dry_run": True}, "预演修改 AR/AP 凭证")
    if dry.get("dry_run") is not True:
        raise _Fail("预演修改 AR/AP 凭证未返回 dry_run=true")
    locked_s = run.cell(q.arap_gl_locked_line_sql(year, key))
    if not locked_s.isdigit():
        raise _Fail(f"凭证 {key.period}期 {key.sign}-{key.no} 未查到 bvalueedit=0 锁定行")
    locked_idx = int(locked_s) - 1
    _expect_err(run, _GL_UPDATE, {**req, "lines": _bump_locked(orig_lines, locked_idx)}, (409, "state_mismatch"), "改动 AR/AP 锁定行金额")
    run.ok(_GL_UPDATE, {**req, "lines": new_lines}, "修改 AR/AP 凭证")
    run.undo.append((_GL_UPDATE, {**req, "lines": orig_lines}, "还原 AR/AP 凭证"))
    bad = run.cell(q.arap_gl_verify_sql(year, key, out_sys, out_no))
    if bad != "0":
        raise _Fail(f"修改 AR/AP 凭证后核对失败（{bad} 处不符：来源列/线索号/锁定标志/明细 ino_id）")
    run.settle(1)
    return "PASS", f"AR/AP 凭证 {key.period}期 {key.sign}-{key.no}（{out_sys}/{out_no}）预演、bvalueedit=0 锁 409、原地修改与回写均通过并已还原"


def _run_one_sale(run: _Run, sbvid: int, old: tuple[str, str, str], label: str) -> tuple[str, dict]:
    old_pz, orig_date, orig_dg = old
    vdate = orig_date or run.env.today
    if old_pz:
        run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": old_pz}, f"先取消旧{label}凭证")
        restore: dict = {"flag": "AR", "type": "sale_invoice", "id": sbvid, "voucher_date": vdate}
        if orig_dg:
            restore["digest"] = orig_dg
        run.undo.append((_ARAP_VOUCHER, restore, f"按原日期 {vdate} 还原旧{label}凭证"))
    ask = {"flag": "AR", "type": "sale_invoice", "id": sbvid, "voucher_date": vdate}
    dry = run.ok(_ARAP_VOUCHER, {**ask, "dry_run": True}, f"预演{label}销售发票制单")
    if dry.get("dry_run") is not True:
        raise _Fail(f"{label}销售发票预演未返回 dry_run=true")
    made = run.ok(_ARAP_VOUCHER, ask, f"{label}销售发票制单")
    pz = str(made.get("pz_id") or "")
    run.undo.append((_ARAP_DROP, {"flag": "AR", "pz_id": pz}, f"取消{label}制单"))
    return pz, made


def _body_arap_fx_red(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    _expect_err(
        run,
        _ARAP_VOUCHER,
        {
            "flag": "AR",
            "type": "sale_invoice",
            "ids": [{"type": "sale_invoice", "id": 1}, {"type": "ar_receipt", "id": 2}],
            "income_accounts": {"1": "600101"},
        },
        (400, "bad_request"),
        "销售发票与收款单合并制单带 income_accounts",
    )
    notes: list[str] = []
    fx_cell = run.cell(q.fx_sale_pick_sql(year))
    if "|" in fx_cell:
        sbvid, cur, old_pz, odate, odg = fx_cell.split("|", 4)
        pz, made = _run_one_sale(run, int(sbvid), (old_pz, odate, odg), "外币")
        if not any(ln.get("currency") == cur and float(ln.get("debit_fc") or 0) != 0 for ln in made.get("lines") or []):
            raise _Fail(f"外币发票制单 {pz} 未写入 {cur} 原币金额")
        run.settle(2 if old_pz else 1)
        notes.append(f"外币发票 {sbvid} 制单 {pz}（{cur}，原日期 {odate or run.env.today} 还原）")
    red_cell = run.cell(q.red_sale_pick_sql(year))
    if "|" in red_cell:
        sbvid, old_pz, odate, odg = red_cell.split("|", 3)
        pz, made = _run_one_sale(run, int(sbvid), (old_pz, odate, odg), "红字")
        if not any(float(ln.get("debit") or 0) < 0 for ln in made.get("lines") or []):
            raise _Fail(f"红字发票制单 {pz} 未记红字负数分录")
        run.settle(2 if old_pz else 1)
        notes.append(f"红字发票 {sbvid} 制单 {pz}（原日期 {odate or run.env.today} 还原）")
    else:
        ref_red = run.cell(q.red_sale_ref_sql())
        if "|" in ref_red:
            notes.append(run_cloned_red_sale(run, int(ref_red.split("|", 1)[0])))
    ap_note = run_cloned_mixed_ap(run)
    if ap_note:
        notes.append(ap_note)
    if not notes:
        return "N/A", "账套挑不到可用的外币、红字或混行发票"
    return "PASS", "；".join(notes)


def _body_writeoff_9p(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    cell = run.cell(q.writeoff_9p_pick_sql(year))
    if "|" not in cell:
        return "N/A", "账套挑不到未制单的应收 9P 核销批次"
    cancel_no, _day = cell.split("|", 1)
    _expect_err(
        run,
        _PROC_VOUCHER,
        {"flag": "AP", "cancel_nos": [cancel_no], "voucher_date": run.env.today, "dry_run": True},
        (400, "bad_request"),
        "9P 应收批次错送 flag=AP",
    )
    orig_opt = run.cell(zq.acc_opt_get_sql("AR", "bHXNeedZd"))
    req = {"flag": "AR", "cancel_nos": [cancel_no], "voucher_date": run.env.today}
    pz = ""
    try:
        run.cell(zq.acc_opt_set_sql("AR", "bHXNeedZd", "False"))
        _expect_err(run, _PROC_VOUCHER, {**req, "dry_run": True}, (409, "state_mismatch"), "bHXNeedZd=False 时 9P 预演")
        run.cell(zq.acc_opt_set_sql("AR", "bHXNeedZd", "True"))
        dry = run.ok(_PROC_VOUCHER, {**req, "dry_run": True}, "预演 9P 核销制单")
        dry_v = (dry.get("detail") or {}).get("voucher") or {}
        if dry.get("dry_run") is not True or dry_v.get("out_sign") != "HX" or dry_v.get("proc_style") != "9P":
            raise _Fail(f"9P 核销制单预演响应异常：{dry_v.get('out_sign')} / {dry_v.get('proc_style')}")
        made = run.ok(_PROC_VOUCHER, req, "正式 9P 核销制单")
        pz = str(made.get("pz_id") or "")
        rows = run.cells(zq.gl_rows_sql(pz))
        if len(rows) < 2 or rows[0].split("|")[6] != "HX":
            raise _Fail(f"9P 核销凭证 {pz} 行数或 coutsign 异常：{rows}")
        run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": pz}, "取消 9P 核销制单")
        pz = ""
        return "PASS", f"9P 核销批次 {cancel_no}：bHXNeedZd=False 409，开启后经引擎制单（{len(rows)} 行 HX）并取消还原"
    finally:
        if pz:
            run.send(_ARAP_DROP, {"flag": "AR", "pz_id": pz})
        run.cell(zq.acc_opt_set_sql("AR", "bHXNeedZd", orig_opt or "False"))


def _body_ap_redo(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    cell = run.cell(q.ap_redo_pick_sql(year))
    if "|" not in cell:
        return "N/A", "账套挑不到未审核未记账的采购发票 AP 凭证"
    pz, _day = cell.split("|", 1)
    marker = "[采购重做测试]"
    base = {"flag": "AP", "type": "purchase_invoice", "pz_id": pz, "digest": marker}
    dry = run.ok(_ARAP_REDO, {**base, "dry_run": True}, "预演 AP 采购发票重做")
    orig_dg = str(((dry.get("before") or [{}])[0]).get("digest") or "")
    _expect_err(run, _ARAP_REDO, {**base, "expect": {"rows_hash": "0" * 64}}, (409, "state_mismatch"), "AP 采购发票重做过期 rows_hash")
    done = run.ok(_ARAP_REDO, {**base, "expect": {"rows_hash": dry["rows_hash"]}}, "正式 AP 采购发票重做")
    run.undo.append((_ARAP_REDO, {"flag": "AP", "type": "purchase_invoice", "pz_id": pz, "digest": orig_dg or "采购"}, "还原 AP 采购发票重做"))
    if not all(ln.get("digest") == marker for ln in done.get("after") or []):
        raise _Fail(f"AP 采购发票重做 {pz} 后摘要未更新")
    run.settle(1)
    return "PASS", f"AP 采购发票凭证 {pz} 预演、过期 hash 409、原号重做并还原成功"


def _body_bad_debt_fx_9g(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    status, probe = run.send(_BAD_DEBT, {"action": "provision", "dry_run": True})
    if tier2_refused(status, probe):
        raise _NotApplicable(f"坏账处理只对测试账套开放（403 {probe.get('code')}）")
    cell = run.cell(q.fx_bad_debt_pick_sql(year))
    if "|" not in cell:
        return "N/A", "账套挑不到有余额的外币应收单"
    cus, cur, vtype, vid = cell.split("|", 3)
    raw = run.cell(bq.para_insert_sql(year))
    para_id = int(raw) if raw.isdigit() else 0
    try:
        return _run_bad_debt_fx_9g(run, cus, cur, vtype, vid)
    finally:
        run.settle(len(run.undo))
        if para_id > 0:
            run.cell(bq.para_delete_sql(para_id, year))


def _run_bad_debt_fx_9g(run: _Run, cus: str, cur: str, vtype: str, vid: str) -> tuple[str, str]:
    req = {"flag": "AR", "action": "occur", "customer": cus, "currency": cur, "lines": [{"type": vtype, "id": vid, "amount": 10.0}]}
    _expect_err(
        run,
        _BAD_DEBT,
        {**req, "lines": [{"type": vtype, "id": vid, "amount": 999999999.0}]},
        (409, "state_mismatch"),
        "外币坏账发生超余额",
    )
    dry_occ = run.ok(_BAD_DEBT, {**req, "dry_run": True}, "预演外币坏账发生 9G")
    if dry_occ.get("dry_run") is not True:
        raise _Fail("外币坏账发生预演未返回 dry_run=true")
    occ = run.ok(_BAD_DEBT, req, "外币坏账发生 9G")
    cno = str(occ.get("cancel_no") or "")
    run.undo.append((_PROC_CANCEL, {"flag": "AR", "cancel_no": cno}, "取消外币坏账发生"))
    pv_req = {"flag": "AR", "cancel_nos": [cno], "voucher_date": run.env.today}
    dry_pv = run.ok(_PROC_VOUCHER, {**pv_req, "dry_run": True}, "预演外币坏账 9G 制单")
    if dry_pv.get("dry_run") is not True:
        raise _Fail("外币坏账 9G 制单预演未返回 dry_run=true")
    made = run.ok(_PROC_VOUCHER, pv_req, "正式外币坏账 9G 制单")
    pz = str(made.get("pz_id") or "")
    run.undo.append((_ARAP_DROP, {"flag": "AR", "pz_id": pz}, "取消外币坏账 9G 制单"))
    rows = run.cells(zq.gl_rows_sql(pz))
    if len(rows) != 2 or rows[0].split("|")[4] != "" or rows[1].split("|")[4] != cur:
        raise _Fail(f"外币坏账 9G 凭证 {pz} 外币列规范化异常：{rows}")
    run.settle(2)
    return "PASS", f"外币应收单 {vid}（{cur}）9G 发生 {cno} → 经引擎制单 {pz}（本币/外币行规范）→ 取消制单并取消坏账成功"


def _body_gl_reverse_partial(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    open_per = run.cell(q.open_gl_period_sql(year))
    src = run.cell(q.posted_gl_pick_sql(year))
    if not open_per.isdigit() or "|" not in src:
        return "N/A", "账套缺少未结账期间或两行已记账手工凭证"
    per_s, sign, no_s, amt_s = src.split("|", 3)
    amt = float(amt_s)
    part = round(amt / 4.0, 2)
    if part <= 0:
        return "N/A", "原凭证金额过小"
    vdate = min(run.env.today, last_day(year, int(open_per)))
    entries = [{"entry": 1, "amount": part}, {"entry": 2, "amount": part}]
    base = {"fiscal_year": year, "period": int(per_s), "sign": sign, "no": int(no_s), "voucher_date": vdate, "entries": entries}
    over = [{"entry": 1, "amount": round(amt + 1.0, 2)}, {"entry": 2, "amount": round(amt + 1.0, 2)}]
    _expect_err(run, _GL_REVERSE, {**base, "entries": over}, (400, "bad_request"), "部分红字冲销超原分录金额")
    dry = run.ok(_GL_REVERSE, {**base, "dry_run": True}, "预演部分红字冲销")
    dry_lines = ((dry.get("detail") or {}).get("voucher") or {}).get("lines") or []
    if dry.get("dry_run") is not True or len(dry_lines) != 2 or abs(float(dry_lines[0].get("debit") or 0) + part) > 0.01:
        raise _Fail("部分红字冲销预演未返回按 entries 缩放后的红字分录")
    r1 = run.ok(_GL_REVERSE, base, "首次部分红字冲销")
    if r1.get("partial") is not True:
        raise _Fail("部分红字冲销未返回 partial=true")
    k1 = {"period": r1["period"], "sign": r1["sign"], "no": r1["no"]}
    run.undo.append((_GL_DELETE, k1, "删除首次红字凭证"))
    run.undo.append((_GL_VOID, k1, "作废首次红字凭证"))
    _expect_err(run, _GL_REVERSE, base, (409, "state_mismatch"), "重复冲销未带 allow_repeat")
    r2 = run.ok(_GL_REVERSE, {**base, "allow_repeat": True}, "二次部分红字冲销（allow_repeat）")
    k2 = {"period": r2["period"], "sign": r2["sign"], "no": r2["no"]}
    run.undo.append((_GL_DELETE, k2, "删除二次红字凭证"))
    run.undo.append((_GL_VOID, k2, "作废二次红字凭证"))
    priors = r2.get("prior_reversals") or []
    if not any(p.get("no") == r1["no"] and p.get("sign") == r1["sign"] for p in priors):
        raise _Fail(f"二次冲销未在 prior_reversals 中列出首次红字凭证：{priors}")
    run.settle(4)
    return "PASS", f"凭证 {per_s}期 {sign}-{no_s} 超额 400、预演、两次部分冲销（含 prior_reversals）并清理成功"


def _body_gl_transfer_fx_repeat(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    per_s = run.cell(q.fx_repeat_period_sql(year))
    if not per_s.isdigit():
        return "N/A", "账套没有未结账且已做过汇兑损益结转的期间"
    per = int(per_s)
    day = last_day(year, per)
    body = {"date": day, "fiscal_year": year, "period": per, "confirm_unposted": True, "dry_run": True}
    st, denied = run.send(_GL_FX, body)
    if tier2_refused(st, denied):
        raise _NotApplicable(f"期末转账只对测试账套开放（403 {denied.get('code')}）")
    if st != 409 or denied.get("code") != "state_mismatch":
        raise _Fail(f"已有汇兑损益凭证时不带 allow_repeat 应 409，实际 {st} {denied.get('code')}")
    ok = run.ok(_GL_FX, {**body, "allow_repeat": True}, "带 allow_repeat 预演汇兑损益结转")
    if ok.get("dry_run") is not True:
        raise _Fail("allow_repeat 预演未返回 dry_run=true")
    return "PASS", f"{year}年{per}期汇兑损益重复结转：默认 409，allow_repeat=true 预演 200"


ARAP_GL_EDIT_OPS = {
    "gl_voucher_update_arap": lambda e, s, _st: _guard(e, s, _body_gl_update_arap),
    "arap_voucher_fx_red": lambda e, s, _st: _guard(e, s, _body_arap_fx_red),
    "arap_voucher_mixed_sign": lambda e, s, _st: _guard(e, s, body_mixed_sign_sale),
    "arap_voucher_writeoff_9p": lambda e, s, _st: _guard(e, s, _body_writeoff_9p),
    "arap_voucher_redo_ap": lambda e, s, _st: _guard(e, s, _body_ap_redo),
    "bad_debt_fx_9g": lambda e, s, _st: _guard(e, s, _body_bad_debt_fx_9g),
    "gl_reverse_partial_repeat": lambda e, s, _st: _guard(e, s, _body_gl_reverse_partial),
    "gl_transfer_fx_repeat": lambda e, s, _st: _guard(e, s, _body_gl_transfer_fx_repeat),
}


def _case(name: str, title: str, op: str, tags: tuple[str, ...], routes: tuple[str, ...]) -> CaseSpec:
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=frozenset(tags), routes=routes)


def arap_gl_edit_cases() -> list[CaseSpec]:
    return [
        _case("gl-voucher-update-arap", "AR/AP 来源凭证经 gl/vouchers/update 原地修改、锁定拒绝与回写核对", "gl_voucher_update_arap", ("gl",), (_GL_LOAD, _GL_UPDATE)),
        _case("arap-voucher-fx-red", "外币、红字销售发票与混行采购发票预演、制单、原日期还原及混合类型参数拒绝", "arap_voucher_fx_red", ("gl", "new:gl:转", "w:sale_invoice", "w:purchase_invoice"), (_ARAP_VOUCHER, _ARAP_DROP)),
        _case("arap-voucher-mixed-sign", "正负混行销售发票（同存货与不同存货净零）预演、应收审核、制单比对与回滚", "arap_voucher_mixed_sign", ("gl", "new:gl:转", "w:sale_invoice"), (_VERIFY, _ARAP_VOUCHER, _ARAP_DROP, _ARAP_REDO)),
        _case("arap-voucher-writeoff-9p", "9P 核销批次处理制单（bHXNeedZd 开关、HX 正式制单与取消还原）", "arap_voucher_writeoff_9p", ("gl", "new:gl:转"), (_PROC_VOUCHER, _ARAP_DROP)),
        _case("arap-voucher-redo-ap", "AP 采购发票凭证预演、过期 hash 拒绝与原号重做", "arap_voucher_redo_ap", ("gl", "w:purchase_invoice"), (_ARAP_REDO,)),
        _case("bad-debt-fx-9g", "外币坏账发生 9G 超额拒绝、预演、发生、引擎制单与取消还原", "bad_debt_fx_9g", ("gl", "new:gl:转"), (_BAD_DEBT, _PROC_VOUCHER, _ARAP_DROP, _PROC_CANCEL)),
        _case("gl-reverse-partial-repeat", "总账部分红字冲销超额拒绝、预演与 allow_repeat 多次冲销", "gl_reverse_partial_repeat", ("gl", "new:gl:转"), (_GL_REVERSE, _GL_VOID, _GL_DELETE)),
        _case("gl-transfer-fx-repeat", "总账汇兑损益结转 allow_repeat 重复结转拒绝与预演", "gl_transfer_fx_repeat", ("gl",), (_GL_FX,)),
    ]
