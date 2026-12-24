"""U8 无界面制单引擎（ArapZdEngine）端到端用例：
- arap-voucher-u8-engine-parity：对比引擎（AP_ZD bCheck=true）与现有桥 arap/voucher 预演分录，记录差异不改原路径；
- arap-voucher-merge-unite：开启 bUnite* 合并选项后走引擎合并制单 + 回写核对 + 取消制单还原；
- arap-voucher-xj：现结发票（XJ）走引擎制单 + 三表回写核对 + 取消制单还原；
- bad-debt-jt4-voucher：直接转销法（iJtStyle=4 / iBadAccDeal=4 + hzrzkm）下 9G 制单 + 取消制单还原。
"""

from __future__ import annotations

from co.e2e.account_values import home_currency
from co.e2e.casespec import arap_zd_engine_sql as zq
from co.e2e.casespec import bad_debt_sql as bq
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.tier2 import tier2_refused

_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_ARAP_VOUCHER = "/v1/arap/voucher"
_ARAP_DROP = "/v1/arap/voucher/delete"
_PROC_VOUCHER = "/v1/arap/process/voucher"
_BAD_DEBT = "/v1/arap/bad_debt"


_UNITE_OFF: tuple[tuple[str, str], ...] = (
    ("bUniteDigest", "False"),
    ("bUniteSettle", "False"),
    ("bUniteNote", "False"),
    ("iUniteDefine", "0"),
    ("iMakeShtStyle", "2"),
    ("iMakShtStyle", "2"),
    ("iCtlMakeShtStyle", "2"),
)


def _norm_flow(flows: list[dict] | None) -> tuple[tuple[str, float, float], ...]:
    out = [
        (str(f.get("item") or ""), round(float(f.get("debit") or 0), 2), round(float(f.get("credit") or 0), 2))
        for f in (flows or [])
    ]
    return tuple(sorted(out))


def _norm_line(ln: dict) -> dict:
    """规范化单行预演分录用于逐行比对（排除 digest）。"""
    return {
        "account": str(ln.get("account") or ""),
        "debit": round(float(ln.get("debit") or 0), 2),
        "credit": round(float(ln.get("credit") or 0), 2),
        "customer": str(ln.get("customer") or ""),
        "supplier": str(ln.get("supplier") or ""),
        "dept": str(ln.get("dept") or ""),
        "person": str(ln.get("person") or ""),
        "item_class": str(ln.get("item_class") or ""),
        "item": str(ln.get("item") or ""),
        "settle": str(ln.get("settle") or ""),
        "doc_no": str(ln.get("doc_no") or ""),
        "doc_date": str(ln.get("doc_date") or ""),
        "currency": str(ln.get("currency") or ""),
        "rate": round(float(ln.get("rate") or 0), 6),
        "fc": round(float(ln.get("fc") or 0), 2),
        "qty": round(float(ln.get("qty") or 0), 6),
        "cash_flow": _norm_flow(ln.get("cash_flow")),
    }


def _check_engine_dry_wording(resp: dict, label: str) -> None:
    msg = str(resp.get("message") or "")
    note = str((((resp.get("detail") or {}).get("voucher") or {}).get("pz_id_note")) or "")
    if "没有调用 U8 组件" in msg or "已随回滚撤销" in msg or "已随回滚撤销" in note:
        raise _Fail(f"{label} 预演文案失实：message={msg!r}, pz_id_note={note!r}")


def _compare_pair(run: _Run, flag: str, kind: str, rows: list[str]) -> str:
    ids = [{"type": kind, "id": int(r.split("|")[0])} for r in rows]
    vdate = max(r.split("|")[2] for r in rows)
    # 制单序时控制：凭证日期不早于本期已有凭证的最晚日期。
    vdate = max(vdate, run.cell(zq.latest_voucher_day_sql(vdate)) or vdate)
    reqs: list[tuple[str, dict]] = [
        ("单张", {"flag": flag, "type": kind, "id": ids[0]["id"], "voucher_date": vdate, "dry_run": True}),
    ]
    if len(ids) >= 2:
        reqs.append(("合并", {"flag": flag, "type": kind, "ids": ids, "voucher_date": vdate, "dry_run": True}))
    saved = {name: run.cell(zq.acc_opt_get_sql(flag, name)) for name, _ in _UNITE_OFF}
    summary: list[str] = []
    try:
        for name, off in _UNITE_OFF:
            run.cell(zq.acc_opt_set_sql(flag, name, off))
        for tag, req in reqs:
            cur = run.ok(_ARAP_VOUCHER, req, f"现有路径预演 {kind}({tag})")
            eng = run.ok(_ARAP_VOUCHER, {**req, "use_engine": True}, f"引擎路径预演 {kind}({tag})")
            summary.append(_assert_parity(kind, tag, cur, eng))
    finally:
        for name, _off in _UNITE_OFF:
            if saved[name]:
                run.cell(zq.acc_opt_set_sql(flag, name, saved[name]))
    return f"{kind}[{', '.join(summary)}]"


def _assert_parity(kind: str, tag: str, cur: dict, eng: dict) -> str:
    _check_engine_dry_wording(eng, f"引擎对照 {kind}({tag})")
    cur_lines = [_norm_line(ln) for ln in (((cur.get("detail") or {}).get("voucher") or {}).get("lines") or [])]
    eng_lines = [_norm_line(ln) for ln in (((eng.get("detail") or {}).get("voucher") or {}).get("lines") or [])]
    if not cur_lines or not eng_lines:
        raise _Fail(f"{kind}({tag}) 预演分录为空：现有 {len(cur_lines)} 行 vs 引擎 {len(eng_lines)} 行")
    if len(cur_lines) != len(eng_lines):
        raise _Fail(f"{kind}({tag}) 全部合并选项关闭下分录行数不一致：现有 {len(cur_lines)} 行 vs 引擎 {len(eng_lines)} 行")
    for idx, (a, b) in enumerate(zip(cur_lines, eng_lines), start=1):
        if a != b:
            raise _Fail(f"{kind}({tag}) 第 {idx} 行分录不一致：现有 {a} vs 引擎 {b}")
    dr = round(sum(ln["debit"] for ln in eng_lines), 2)
    return f"{tag}:借贷={dr}/{len(eng_lines)}行一致"


def _parity_side_ap(run: _Run, year: int, notes: list[str]) -> None:
    for kind in ("ap_payment", "purchase_invoice", "ap_bill"):
        rows = run.cells(zq.pick_unvouchered_ap_pair_sql(kind, year))
        if rows:
            notes.append(_compare_pair(run, "AP", kind, rows[:2]))
            return
    tpl = run.pick(zq.pick_payment_template_sql(year), 5)
    if tpl is None:
        return
    sup, sscode, bank, ap_code, dept = tpl
    mark = len(run.undo)
    try:
        p1, c1 = _make_payment(run, sup, (sscode, bank, ap_code, dept), 100.0)
        p2, c2 = _make_payment(run, sup, (sscode, bank, ap_code, dept), 200.0)
        rows = [f"{p1}|{c1}|{run.env.today}", f"{p2}|{c2}|{run.env.today}"]
        notes.append(_compare_pair(run, "AP", "ap_payment", rows))
    finally:
        run.settle(len(run.undo) - mark)


def _body_engine_parity(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    notes: list[str] = []
    for kind in ("ar_receipt", "sale_invoice", "ar_bill"):
        rows = run.cells(zq.pick_unvouchered_pair_sql(kind, year))
        if len(rows) == 2:
            notes.append(_compare_pair(run, "AR", kind, rows))
    if not notes:
        tpl = run.pick(zq.pick_receipt_template_sql(year), 5)
        if tpl is None:
            return "N/A", "账套缺少成对未制单应收单据及收款单模板可做引擎预演对照"
        cus, sscode, bank, ar_code, dept = tpl
        try:
            r1, c1 = _make_receipt(run, cus, (sscode, bank, ar_code, dept), 100.0)
            r2, c2 = _make_receipt(run, cus, (sscode, bank, ar_code, dept), 200.0)
            rows = [f"{r1}|{c1}|{run.env.today}", f"{r2}|{c2}|{run.env.today}"]
            notes.append(_compare_pair(run, "AR", "ar_receipt", rows))
        finally:
            run.settle(len(run.undo))
    _parity_side_ap(run, year, notes)
    return "PASS", "引擎 vs 现有（全合并选项关闭）逐行对照：" + "；".join(notes)


def _make_payment(run: _Run, sup: str, tpl: tuple[str, str, str, str], amount: float) -> tuple[int, str]:
    sscode, bank, ap_code, dept = tpl
    head: dict = {"cDwCode": sup, "cSSCode": sscode, "cCode": bank, "dVouchDate": run.env.today, "cexch_name": home_currency(run.env.bag), "iExchRate": 1}
    if dept:
        head["cDeptCode"] = dept
    body = {"type": "ap_payment", "head": head, "lines": [{"iType": 0, "cKm": ap_code, "iAmt": amount, "iAmt_f": amount}]}
    created = run.ok(_CREATE, body, "新建测试付款单")
    pid = int(created.get("id") or 0)
    code = str(created.get("code") or "")
    run.drop("ap_payment", pid)
    run.ok(_VERIFY, {"type": "ap_payment", "id": pid, "action": "verify"}, f"审核测试付款单 {pid}")
    run.unverify("ap_payment", pid)
    return pid, code


def _make_receipt(run: _Run, cus: str, tpl: tuple[str, str, str, str], amount: float) -> tuple[int, str]:
    sscode, bank, ar_code, dept = tpl
    head: dict = {"cDwCode": cus, "cSSCode": sscode, "cCode": bank, "dVouchDate": run.env.today, "cexch_name": home_currency(run.env.bag), "iExchRate": 1}
    if dept:
        head["cDeptCode"] = dept
    body = {"type": "ar_receipt", "head": head, "lines": [{"iType": 0, "cKm": ar_code, "iAmt": amount, "iAmt_f": amount}]}
    created = run.ok(_CREATE, body, "新建测试收款单")
    rid = int(created.get("id") or 0)
    code = str(created.get("code") or "")
    run.drop("ar_receipt", rid)
    run.ok(_VERIFY, {"type": "ar_receipt", "id": rid, "action": "verify"}, f"审核测试收款单 {rid}")
    run.unverify("ar_receipt", rid)
    return rid, code


def _body_merge_unite(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    tpl = run.pick(zq.pick_receipt_template_sql(year), 5)
    if tpl is None:
        return "N/A", "账套挑不到本币银行结算收款单模板"
    cus, sscode, bank, ar_code, dept = tpl
    r1, _c1 = _make_receipt(run, cus, (sscode, bank, ar_code, dept), 100.0)
    r2, _c2 = _make_receipt(run, cus, (sscode, bank, ar_code, dept), 200.0)
    opts = ("bUniteDigest", "bUniteSettle", "bUniteNote", "iMakeShtStyle", "iCtlMakeShtStyle")
    saved = {name: run.cell(zq.acc_opt_get_sql("AR", name)) for name in opts}
    pz = ""
    try:
        for name in ("bUniteDigest", "bUniteSettle", "bUniteNote"):
            run.cell(zq.acc_opt_set_sql("AR", name, "True"))
        for name in ("iMakeShtStyle", "iCtlMakeShtStyle"):
            run.cell(zq.acc_opt_set_sql("AR", name, "1"))
        req = {
            "flag": "AR",
            "type": "ar_receipt",
            "ids": [{"type": "ar_receipt", "id": r1}, {"type": "ar_receipt", "id": r2}],
            "voucher_date": run.env.today,
            "digest": "合并引擎测试",
        }
        dry = run.ok(_ARAP_VOUCHER, {**req, "dry_run": True}, "预演开启 bUnite* 合并制单")
        _check_engine_dry_wording(dry, "合并制单引擎")
        dry_lines = ((dry.get("detail") or {}).get("voucher") or {}).get("lines") or []
        if len(dry_lines) > 3:
            raise _Fail(f"开启 bUnite* 合并制单应压缩同科目分录（期望 <=3 行，实际 {len(dry_lines)} 行）")
        made = run.ok(_ARAP_VOUCHER, req, "正式开启 bUnite* 合并制单")
        pz = str(made.get("pz_id") or "")
        rows = run.cells(zq.gl_rows_sql(pz))
        if not rows or rows[0].split("|")[9] != "2":
            raise _Fail(f"合并制单 {pz} 的 idoc 应为 2：{rows}")
        run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": pz}, "取消合并制单")
        pz = ""
        return "PASS", f"开启 bUnite* 合并制单两张收款单（{r1}/{r2}）经引擎压缩为 {len(rows)} 行（idoc=2）并取消还原"
    finally:
        if pz:
            run.send(_ARAP_DROP, {"flag": "AR", "pz_id": pz})
        for name, val in saved.items():
            run.cell(zq.acc_opt_set_sql("AR", name, val or ("False" if name.startswith("b") else "2")))
        run.settle(len(run.undo))


def _xj_cash_items(run: _Run, req: dict, cash_code: str) -> dict:
    """若账套要求现金流量项目且数据来源无法自动确定，则按 409 提示逐个补上 cash_items。"""
    items: dict[str, str] = {}
    for _ in range(6):
        ask = {**req, "dry_run": True, **({"cash_items": items} if items else {})}
        st, got = run.send(_ARAP_VOUCHER, ask)
        if tier2_refused(st, got):
            raise _NotApplicable(f"现结发票（XJ）制单只对测试账套开放（403 {got.get('code')}）")
        if st == 409 and got.get("code") == "state_mismatch" and "现结发票请在 U8 客户端制单" in str(got.get("message") or ""):
            raise _NotApplicable("非测试账套现结发票维持 409 原文案拒绝（现结发票请在 U8 客户端制单）")
        if st == 200:
            return items
        msg = str(got.get("message") or "")
        if st == 409 and "现金流量项目无法按数据来源唯一确定" in msg and cash_code:
            acct = msg.split("科目 ", 1)[-1].split(" ", 1)[0].strip()
            if acct and acct not in items:
                items[acct] = cash_code
                continue
        raise _Fail(f"预演现结发票 XJ 制单失败：{st} {got.get('code')} {msg}")
    return items


def _check_xj_orig_refused(run: _Run, base_req: dict, inv_info: tuple[int, str, str, str, str]) -> None:
    sbvid, inv_code, inv_day, old_pz, old_date = inv_info
    if not old_pz:
        return
    st_dup, got_dup = run.send(_ARAP_VOUCHER, {**base_req, "dry_run": True})
    if tier2_refused(st_dup, got_dup):
        raise _NotApplicable(f"现结发票（XJ）制单只对测试账套开放（403 {got_dup.get('code')}）")
    if st_dup != 409 or got_dup.get("code") != "state_mismatch":
        raise _Fail(f"原发票行已制单时 XJ 引擎应 409 拒绝，实际 {st_dup} {got_dup}")
    run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": old_pz}, f"暂取消发票 {inv_code} 原凭证 {old_pz}")
    run.undo.append((_ARAP_VOUCHER, {"flag": "AR", "type": "sale_invoice", "id": sbvid, "voucher_date": old_date or inv_day}, "还原发票原凭证"))


def _body_xj(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    inv = run.pick(zq.pick_xj_invoice_sql(year), 8)
    tpl = run.pick(zq.pick_receipt_template_sql(year), 5)
    if inv is None or tpl is None:
        return "N/A", "账套挑不到单行销售发票或银行结算模板"
    sbvid_s, inv_code, inv_cus, inv_day, inv_amt, inv_per, old_pz, old_date = inv
    sbvid = int(sbvid_s)
    _tc, sscode, bank, ar_code, dept = tpl
    cash_code = run.cell(zq.pick_cash_item_sql())
    rid, rcode = _make_receipt(run, inv_cus, (sscode, bank, ar_code, dept), float(inv_amt))
    raw_ss = run.cell(zq.ensure_sstyle_sql(year, sscode, bank))
    ss_id = int(raw_ss) if raw_ss.isdigit() else 0
    cno = run.cell(zq.setup_xj_row_sql((inv_code, inv_cus, inv_amt, inv_day, int(inv_per)), (rcode, sscode, bank)))
    pz = ""
    try:
        vdate = max(inv_day, old_date or inv_day, run.env.today)
        base_req: dict = {"flag": "AR", "type": "sale_invoice", "id": sbvid, "voucher_date": vdate}
        _check_xj_orig_refused(run, base_req, (sbvid, inv_code, inv_day, old_pz, old_date))
        cash_items = _xj_cash_items(run, base_req, cash_code)
        req = {**base_req, **({"cash_items": cash_items} if cash_items else {})}
        dry = run.ok(_ARAP_VOUCHER, {**req, "dry_run": True}, "预演现结发票 XJ 制单")
        if dry.get("dry_run") is not True:
            raise _Fail("现结发票 XJ 预演未返回 dry_run=true")
        _check_engine_dry_wording(dry, "现结发票 XJ")
        made = run.ok(_ARAP_VOUCHER, req, "正式现结发票 XJ 制单")
        pz = str(made.get("pz_id") or "")
        rows = run.cells(zq.gl_rows_sql(pz))
        if len(rows) < 2 or rows[0].split("|")[5] == "" or any(r.split("|")[5] != "" for r in rows[1:]):
            raise _Fail(f"现结发票 {pz} 结算方式列规范化异常：{rows}")
        state = run.cell(zq.xj_backlink_state_sql(sbvid, rid, cno, pz))
        if state != "2|1|1":
            raise _Fail(f"现结发票 {pz} 三表回写不完整（期望 2|1|1，实际 {state}）")
        run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": pz}, "取消现结发票制单")
        pz = ""
        cleared = run.cell(zq.xj_backlink_state_sql(sbvid, rid, cno, ""))
        if cleared != "2|1|1":
            raise _Fail(f"取消现结制单后三表未清空：{cleared}")
        return "PASS", f"现结销售发票 {inv_code}（{cno}）经引擎制单 {len(rows)} 行、三表回写与取消还原均通过"
    finally:
        if pz:
            run.send(_ARAP_DROP, {"flag": "AR", "pz_id": pz})
        run.cell(zq.cleanup_xj_row_sql(cno))
        if ss_id > 0:
            run.cell(zq.delete_sstyle_sql(ss_id))
        run.settle(len(run.undo))


def _body_jt4_voucher(run: _Run) -> tuple[str, str]:
    status, probe = run.send(_BAD_DEBT, {"action": "provision", "dry_run": True})
    if tier2_refused(status, probe):
        raise _NotApplicable(f"坏账处理只对测试账套开放（403 {probe.get('code')}）")
    year = int(run.env.today[:4])
    raw_para = run.cell(bq.para_insert_sql(year))
    para_id = int(raw_para) if raw_para.isdigit() else 0
    try:
        return _run_jt4_voucher(run, year)
    finally:
        if para_id > 0:
            run.cell(bq.para_delete_sql(para_id, year))


def _run_jt4_voucher(run: _Run, year: int) -> tuple[str, str]:
    snap = run.pick(zq.bad_jt4_snapshot_sql(year), 4)
    bill = run.pick(zq.pick_cny_bill_for_jt4_sql(year), 5)
    if snap is None or bill is None or not snap[2]:
        return "N/A", "账套缺少坏账参数对方科目 cDyCode 或可用本币应收单"
    old_deal, old_style, dy_code, old_hz = snap
    cus, vtype, vid, ar_code, per_s = bill
    cno = f"HZAR{year}999900001"
    pz = ""
    try:
        run.cell(zq.bad_jt4_apply_sql(year, "4", "4", dy_code))
        run.cell(zq.insert_jt4_9g_sql(cno, (cus, vtype, vid, ar_code, int(per_s)), run.env.today))
        req = {"flag": "AR", "cancel_nos": [cno], "voucher_date": run.env.today}
        dry = run.ok(_PROC_VOUCHER, {**req, "dry_run": True}, "预演直接转销法 9G 制单")
        if dry.get("dry_run") is not True:
            raise _Fail("直接转销法 9G 预演未返回 dry_run=true")
        _check_engine_dry_wording(dry, "直接转销法 9G")
        made = run.ok(_PROC_VOUCHER, req, "正式直接转销法 9G 制单")
        pz = str(made.get("pz_id") or "")
        rows = run.cells(zq.gl_rows_sql(pz))
        if len(rows) != 2 or rows[0].split("|")[1] != dy_code or rows[0].split("|")[6] != "JT":
            raise _Fail(f"直接转销法 9G 凭证 {pz} 借方应为对方科目 {dy_code}（JT）：{rows}")
        run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": pz}, "取消直接转销法 9G 制单")
        pz = ""
        return "PASS", f"直接转销法（iJtStyle=4）9G 批次 {cno} 经引擎借 {dy_code} / 贷 {ar_code} 制单并取消还原"
    finally:
        if pz:
            run.send(_ARAP_DROP, {"flag": "AR", "pz_id": pz})
        run.cell(zq.delete_proc_rows_sql(cno))
        run.cell(zq.bad_jt4_apply_sql(year, old_deal, old_style, old_hz))


ARAP_ZD_ENGINE_OPS = {
    "arap_voucher_u8_engine_parity": lambda e, s, _st: _guard(e, s, _body_engine_parity),
    "arap_voucher_merge_unite": lambda e, s, _st: _guard(e, s, _body_merge_unite),
    "arap_voucher_xj": lambda e, s, _st: _guard(e, s, _body_xj),
    "bad_debt_jt4_voucher": lambda e, s, _st: _guard(e, s, _body_jt4_voucher),
}


def _case(name: str, title: str, op: str, tags: tuple[str, ...], routes: tuple[str, ...]) -> CaseSpec:
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=frozenset(tags), routes=routes)


def arap_zd_engine_cases() -> list[CaseSpec]:
    return [
        _case("arap-voucher-u8-engine-parity", "U8 制单引擎（AP_ZD）与现有 arap/voucher 逐行对照（全合并选项关闭）", "arap_voucher_u8_engine_parity", ("gl", "w:ar_receipt", "w:ap_payment"), (_CREATE, _VERIFY, _ARAP_VOUCHER, _DELETE)),
        _case("arap-voucher-merge-unite", "开启 bUnite* 合并选项走 U8 制单引擎合并制单与取消还原", "arap_voucher_merge_unite", ("gl", "new:gl:转", "w:ar_receipt"), (_CREATE, _VERIFY, _ARAP_VOUCHER, _ARAP_DROP, _DELETE)),
        _case("arap-voucher-xj", "现结发票（XJ，测试账套）走 U8 制单引擎制单、三表回写核对与取消还原", "arap_voucher_xj", ("gl", "new:gl:收", "w:ar_receipt"), (_CREATE, _VERIFY, _ARAP_VOUCHER, _ARAP_DROP, _DELETE)),
        _case("bad-debt-jt4-voucher", "直接转销法（iJtStyle=4）坏账发生 9G 经 U8 制单引擎制单与取消还原", "bad_debt_jt4_voucher", ("gl", "new:gl:转"), (_PROC_VOUCHER, _ARAP_DROP)),
    ]
