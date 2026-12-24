"""应收应付写入扩展端到端用例（修改单位/币种/汇率、单据行外币、退款核销、规则核销与取消）。

全部用例动态挑档案、自建单据并在结束或失败时清理（AccInformation 选项也在 finally 恢复），不做静默跳过。
4 条用例覆盖：
- arap-edit-fx-partner：收款单改单位/币种/汇率与字段 + 2 行应收单行外币汇率与表头改单位同步全部表体行 + 拒绝。
- arap-refund-writeoff：客户退款单核销红字应收单（dry_run、手工、自动核销）+ 取消核销还原并逐列核对。
- arap-writeoff-cancel-ext：已结账期间拒绝、合同核销拒绝、`bAR2Cancel=1` 仍走删行路径并全额还原。
- arap-writeoff-auto-rule：`iHxRule=1` 下手工核销跨部门 409 拒绝 + 自动核销按部门精确匹配（dep2 配 dep2，dep1 不动）+ 取消。
"""

from __future__ import annotations

from dataclasses import dataclass

from co.e2e.account_values import NO_FOREIGN, fx_currency
from co.e2e.casespec.arap_edit_more_sql import (
    acc_opt_sql,
    bill_lines_dw_sql,
    bill_remain_sql,
    bill_snap_sql,
    close_snap_sql,
    closed_9p_sql,
    count_9p_sql,
    flip_bill_red_sql,
    masters_sql,
    pick_multiline_inv_sql,
    pick_uniform_sale_inv_sql,
    set_acc_opt_sql,
    set_detail_dept_sql,
    stamp_9p_contract_sql,
    stamp_receipt_dw_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import Fail, Undo, ok, refused, row, rowcount, send, with_restore
from co.e2e.casespec.model import CaseSpec, Step

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_HX = "/v1/arap/writeoff"
_HXC = "/v1/arap/writeoff/cancel"
_HXA = "/v1/arap/writeoff/auto"


@dataclass(frozen=True)
class _Masters:
    cus1: str
    cus2: str
    ven: str
    dep1: str
    dep2: str
    ss: str
    fx: str
    bank_rmb: str
    bank_fx: str
    ar_rmb: str
    ar_fx: str
    ap_rmb: str
    inc_rmb: str
    home: str


def _year(env: Env) -> int:
    return int(env.today[:4]) if env.today and len(env.today) >= 4 else int(env.year)


def _masters(env: Env, spec: CaseSpec) -> _Masters | None:
    parts = row(env, spec, masters_sql(_year(env), fx_currency(env.bag)))
    if len(parts) < 14:
        return None
    m = _Masters(*parts[:14])
    need = (m.cus1, m.cus2, m.ven, m.ss, m.bank_rmb, m.ar_rmb, m.ap_rmb, m.inc_rmb)
    return m if all(need) else None


def _check(cond: bool, msg: str) -> None:
    if not cond:
        raise Fail(msg)


def _new_doc(env: Env, kind: str, head: dict, lines: list[dict]) -> tuple[int, str]:
    res = ok(env, _CREATE, {"type": kind, "head": head, "lines": lines}, "新建 " + kind)
    doc_id = int(res.get("id") or 0)
    code = str(res.get("code") or "")
    _check(doc_id > 0 and code != "", f"新建 {kind} 未返回 id/code")
    return doc_id, code


def _undo_doc(env: Env, kind: str, doc_id: int, verified: bool = False) -> Undo:
    def _do() -> str:
        if verified:
            send(env, _VERIFY, {"type": kind, "id": doc_id, "action": "unverify"})
        st, pl = send(env, _DELETE, {"type": kind, "id": doc_id})
        return "" if st == 200 else f"删 {kind}:{doc_id} 失败 {st} {pl.get('message')}"

    return _do


def _undo_opt(env: Env, spec: CaseSpec, sys_id: str, name: str, old_val: str) -> Undo:
    def _do() -> str:
        n = rowcount(env, spec, set_acc_opt_sql(sys_id, name, old_val))
        return "" if n == 1 else f"恢复 {sys_id}.{name}={old_val} 影响 {n} 行"

    return _do


def _undo_hx(env: Env, flag: str, cno: str) -> Undo:
    def _do() -> str:
        st, pl = send(env, _HXC, {"flag": flag, "cancel_no": cno})
        return "" if st in (200, 404) else f"取消核销 {cno} 失败 {st} {pl.get('message')}"

    return _do


def _undo_clear_contract(env: Env, spec: CaseSpec, flag: str, cno: str) -> Undo:
    def _do() -> str:
        rowcount(env, spec, stamp_9p_contract_sql(flag, cno, ""))
        return ""

    return _do


def _undo_receipt_dw(env: Env, spec: CaseSpec, code: str, old_dw: str) -> Undo:
    def _do() -> str:
        rowcount(env, spec, stamp_receipt_dw_sql("AR", "48", code, old_dw))
        return ""

    return _do


def _drain(undos: list[tuple[str, Undo]]) -> str:
    errs: list[str] = []
    for what, fn in undos:
        try:
            msg = fn()
            if msg:
                errs.append(f"{what}: {msg}")
        except Exception as exc:
            errs.append(f"{what}: {exc}")
    return "；".join(errs)


def _run_guarded(undos: list[tuple[str, Undo]], body) -> tuple[str, str]:
    return with_restore(body, (("清理", lambda: _drain(undos)),))


def _undo_detail_dept(env: Env, spec: CaseSpec, flag: str, auto_id: int, old_dept: str) -> Undo:
    tbl = "Ap_Detail" if flag == "AP" else "Ar_Detail"

    def _do() -> str:
        n = rowcount(env, spec, set_detail_dept_sql(flag, auto_id, old_dept))
        return "" if n == 1 else f"恢复 {tbl}({auto_id}).cDeptCode 影响 {n} 行"

    return _do


def _mk_close(env: Env, m: _Masters, kind: str, amt: float, dep: str = "") -> tuple[int, str]:
    is_ap = kind in ("ap_payment", "ap_refund")
    dw, km = (m.ven, m.ap_rmb) if is_ap else (m.cus1, m.ar_rmb)
    head = {"cDwCode": dw, "cSSCode": m.ss, "cCode": m.bank_rmb, "cDigest": "往来修改测试"}
    if dep:
        head["cDeptCode"] = dep
    line = {"cKm": km, "iAmt": amt}
    if dep:
        line["cDepCode"] = dep
    return _new_doc(env, kind, head, [line])


def _mk_bill(env: Env, m: _Masters, dw: str, amt: float, dep: str = "") -> tuple[int, str]:
    head = {"cDwCode": dw, "cCode": m.ar_rmb, "cDigest": "往来修改测试"}
    if dep:
        head["cDeptCode"] = dep
    line = {"cCode": m.inc_rmb, "iAmount": amt}
    if dep:
        line["cDeptCode"] = dep
    return _new_doc(env, "ar_bill", head, [line])


def _run_edit_fx_partner(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    m = _masters(env, spec)
    if m is None:
        return "FAIL", "缺少基础档案"
    if not m.fx:
        return "N/A", NO_FOREIGN
    if not (m.bank_fx and m.ar_fx):
        return "N/A", f"科目表里没有核算{m.fx}的末级银行科目或应收受控科目"
    undos: list[tuple[str, Undo]] = []

    def body() -> tuple[str, str]:
        rid, _ = _mk_close(env, m, "ar_receipt", 100.0)
        undos.insert(0, ("删收款单", _undo_doc(env, "ar_receipt", rid)))
        lid = int(row(env, spec, close_snap_sql(rid))[7])
        upd_head = {"cDwCode": m.cus2, "cexch_name": m.fx, "iExchRate": "7.2", "cCode": m.bank_fx, "cNatBank": "测试行"}
        upd_line = {"op": "update", "line_id": lid, "cKm": m.ar_fx, "cStageCode": "ST1"}
        ok(env, _UPDATE, {"type": "ar_receipt", "id": rid, "head": upd_head, "lines": [upd_line]}, "改收款单单位币种汇率")
        s2 = row(env, spec, close_snap_sql(rid))
        _check(s2[0] == m.cus2 and s2[1] == m.cus2 and s2[2] == m.fx, f"收款单单位/币种未落库: {s2}")
        _check(s2[4] == "720.00" and s2[5] == "100.00" and s2[8] == "测试行" and s2[9] == "ST1", f"收款单金额/字段不符: {s2}")
        refused(env, _UPDATE, {"type": "ar_receipt", "id": rid, "head": {"cCode": m.bank_rmb}}, (409, "u8_rejected", "币种与科目不一致"), "币种不匹配应拒")
        bid, _ = _new_doc(
            env,
            "ar_bill",
            {"cDwCode": m.cus1, "cCode": m.ar_rmb, "cDigest": "行外币测试"},
            [
                {"cCode": m.bank_fx, "cexch_name": m.fx, "iExchRate": "7.2", "iAmount_f": 100.0, "iAmount": 720.0},
                {"cCode": m.inc_rmb, "iAmount": 50.0},
            ],
        )
        undos.insert(0, ("删应收单", _undo_doc(env, "ar_bill", bid)))
        bs = row(env, spec, bill_snap_sql(bid))
        _check(bs[2] == m.home and bs[3] == "770.00" and bs[5] == m.fx and bs[7] == "720.00" and bs[8] == "100.00", f"行外币新增不符: {bs}")
        ok(env, _UPDATE, {"type": "ar_bill", "id": bid, "head": {"cDwCode": m.cus2}, "lines": [{"op": "update", "line_id": int(bs[9]), "iExchRate": "7.5"}]}, "改单位与行1汇率(行2不动)")
        bs2 = row(env, spec, bill_snap_sql(bid))
        _check(bs2[0] == m.cus2 and bs2[3] == "800.00" and bs2[7] == "750.00", f"行外币修改不符: {bs2}")
        dw_chk = row(env, spec, bill_lines_dw_sql(bid, m.cus2))
        _check(dw_chk == ["2", "2"], f"表头改单位未同步全部表体行: {dw_chk}")
        return "PASS", "改单位/币种/汇率、行外币汇率、两行应收单全行单位同步均回读一致"

    return _run_guarded(undos, body)


def _run_refund_writeoff(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    m = _masters(env, spec)
    if m is None:
        return "FAIL", "缺少基础档案"
    undos: list[tuple[str, Undo]] = []

    def body() -> tuple[str, str]:
        bid, _ = _mk_bill(env, m, m.cus1, 100.0)
        undos.insert(0, ("删红字应收单", _undo_doc(env, "ar_bill", bid, verified=True)))
        _check(rowcount(env, spec, flip_bill_red_sql(bid)) >= 1, "置红字应收单失败")
        ok(env, _VERIFY, {"type": "ar_bill", "id": bid, "action": "verify"}, "审核红字应收单")
        rid, _ = _mk_close(env, m, "ar_refund", 100.0)
        undos.insert(0, ("删客户退款单", _undo_doc(env, "ar_refund", rid, verified=True)))
        ok(env, _VERIFY, {"type": "ar_refund", "id": rid, "action": "verify"}, "审核客户退款单")
        dry = ok(env, _HX, {"receipt": {"type": "ar_refund", "id": rid}, "items": [{"type": "ar_bill", "id": bid, "amount": 40.0}], "dry_run": True}, "退款核销预演")
        _check(dry.get("dry_run") is True, "预演标记缺失")
        w1 = ok(env, _HX, {"receipt": {"type": "ar_refund", "id": rid}, "items": [{"type": "ar_bill", "id": bid, "amount": 40.0}]}, "退款手工核销")
        cno1 = str(w1.get("cancel_no") or "")
        undos.insert(0, ("取消退款手工核销", _undo_hx(env, "AR", cno1)))
        _check(cno1.startswith("HXAR") and row(env, spec, close_snap_sql(rid))[6] == "60.00", f"手工核销余额不符: {w1}")
        _check(row(env, spec, bill_remain_sql(bid)) == ["60.00", "60.00"], "红字应收单剩余不符")
        w2 = ok(env, _HXA, {"flag": "AR", "partner": m.cus1, "receipt": {"type": "ar_refund", "id": rid}, "targets": [{"type": "ar_bill", "id": bid}]}, "退款自动核销")
        batches = w2.get("batches") or []
        _check(len(batches) == 1, f"自动核销应 1 批: {w2}")
        cno2 = str(batches[0].get("cancel_no") or "")
        undos.insert(0, ("取消退款自动核销", _undo_hx(env, "AR", cno2)))
        _check(row(env, spec, close_snap_sql(rid))[6] == "0.00" and row(env, spec, bill_remain_sql(bid)) == ["0.00", "0.00"], "自动核销后应归零")
        ok(env, _HXC, {"flag": "AR", "cancel_no": cno2}, "取消退款自动核销")
        ok(env, _HXC, {"flag": "AR", "cancel_no": cno1}, "取消退款手工核销")
        cs = row(env, spec, close_snap_sql(rid))
        _check(cs[6] == "100.00" and cs[10] == "100.00" and cs[11] == "", f"取消核销后退款单未还原: {cs}")
        _check(row(env, spec, bill_remain_sql(bid)) == ["100.00", "100.00"], "取消核销后红字应收单未还原")
        return "PASS", f"退款手工({cno1})/自动({cno2})核销及取消逐列还原均通过"

    return _run_guarded(undos, body)


def _run_cancel_ext(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    m = _masters(env, spec)
    if m is None:
        return "FAIL", "缺少基础档案"
    old_opt = (row(env, spec, acc_opt_sql("AR", "bAR2Cancel")) or ["0"])[0]
    undos: list[tuple[str, Undo]] = []

    def body() -> tuple[str, str]:
        closed = row(env, spec, closed_9p_sql("AR", _year(env)))
        _check(bool(closed and closed[0]), "账套缺少已结账期间未制单 9P 批次（禁止静默跳过）")
        refused(env, _HXC, {"flag": "AR", "cancel_no": closed[0]}, (409, "state_mismatch", "已结账"), "已结账期间应拒")
        bid, _ = _mk_bill(env, m, m.cus1, 50.0)
        undos.insert(0, ("删应收单", _undo_doc(env, "ar_bill", bid, verified=True)))
        ok(env, _VERIFY, {"type": "ar_bill", "id": bid, "action": "verify"}, "审核应收单")
        rid, _ = _mk_close(env, m, "ar_receipt", 50.0)
        undos.insert(0, ("删收款单", _undo_doc(env, "ar_receipt", rid, verified=True)))
        ok(env, _VERIFY, {"type": "ar_receipt", "id": rid, "action": "verify"}, "审核收款单")
        cno = str(ok(env, _HX, {"receipt": {"type": "ar_receipt", "id": rid}, "items": [{"type": "ar_bill", "id": bid, "amount": 50.0}]}, "核销").get("cancel_no") or "")
        undos.insert(0, ("取消核销", _undo_hx(env, "AR", cno)))
        undos.insert(0, ("清合同号", _undo_clear_contract(env, spec, "AR", cno)))
        _check(rowcount(env, spec, stamp_9p_contract_sql("AR", cno, "TESTHT01")) >= 2, "写合同号失败")
        refused(env, _HXC, {"flag": "AR", "cancel_no": cno}, (409, "state_mismatch", "合同"), "带合同 9P 应保留拒绝")
        _check(rowcount(env, spec, stamp_9p_contract_sql("AR", cno, "")) >= 2, "清合同号失败")
        _check(rowcount(env, spec, set_acc_opt_sql("AR", "bAR2Cancel", "1")) >= 1, "开启 bAR2Cancel 失败")
        undos.insert(0, ("恢复 bAR2Cancel", _undo_opt(env, spec, "AR", "bAR2Cancel", old_opt)))
        res = ok(env, _HXC, {"flag": "AR", "cancel_no": cno}, "bAR2Cancel=1 仍走删行取消核销")
        _check("clue_cancel_no" not in res, f"不应再返回 clue_cancel_no: {res}")
        _check(row(env, spec, count_9p_sql("AR", cno))[0] == "0", "bAR2Cancel=1 取消后 9P 行未删净")
        _check(row(env, spec, close_snap_sql(rid))[6] == "50.00" and row(env, spec, bill_remain_sql(bid)) == ["50.00", "50.00"], "取消后余额未还原")
        return "PASS", f"结账拒绝({closed[0]})、合同拒绝、bAR2Cancel=1 删行取消({cno})均通过"

    return _run_guarded(undos, body)


def _check_merged_guard(
    env: Env, spec: CaseSpec, undos: list[tuple[str, Undo]], m: _Masters, docs: tuple[int, str, int]
) -> None:
    r1, r1_code, bid = docs
    undos.insert(0, ("恢复收款单明细单位", _undo_receipt_dw(env, spec, r1_code, m.cus1)))
    _check(rowcount(env, spec, stamp_receipt_dw_sql("AR", "48", r1_code, m.cus2)) >= 1, "改收款单明细单位失败")
    refused(
        env,
        _HX,
        {"receipt": {"type": "ar_receipt", "id": r1}, "items": [{"type": "ar_bill", "id": bid, "amount": 50.0}]},
        (409, "state_mismatch", "并账"),
        "并账收款单手工核销应 409 拒绝",
    )
    auto = ok(
        env,
        _HXA,
        {"flag": "AR", "partner": m.cus1, "receipt": {"type": "ar_receipt", "id": r1}, "targets": [{"type": "ar_bill", "id": bid}], "dry_run": True},
        "并账收款单自动核销试算应跳过并报告",
    )
    sk = auto.get("skipped") or []
    _check(not (auto.get("plan") or []) and any(s.get("side") == "receipt" and s.get("id") == r1 for s in sk), f"并账收款单应记入 skipped: {auto}")
    _check(rowcount(env, spec, stamp_receipt_dw_sql("AR", "48", r1_code, m.cus1)) >= 1, "恢复收款单明细单位失败")


def _check_r_diff(env: Env, spec: CaseSpec, undos: list[tuple[str, Undo]], m: _Masters) -> None:
    inv = row(env, spec, pick_multiline_inv_sql(env.today))
    _check(len(inv) >= 6 and inv[0] != "", "账套缺少未核销多行销售发票（禁止静默跳过）")
    sbvid, cus, a1, a2, old1, old2 = int(inv[0]), inv[1], int(inv[2]), int(inv[3]), inv[4], inv[5]
    r_inv, _ = _new_doc(
        env,
        "ar_receipt",
        {"cDwCode": cus, "cSSCode": m.ss, "cCode": m.bank_rmb, "cDigest": "往来修改测试", "cDeptCode": m.dep1},
        [{"cKm": m.ar_rmb, "iAmt": 50.0, "cDepCode": m.dep1}],
    )
    undos.insert(0, ("删多行检查收款单", _undo_doc(env, "ar_receipt", r_inv, verified=True)))
    ok(env, _VERIFY, {"type": "ar_receipt", "id": r_inv, "action": "verify"}, "审核多行检查收款单")
    b_inv, _ = _mk_bill(env, m, cus, 50.0, dep=m.dep1)
    undos.insert(0, ("删多行检查应收单", _undo_doc(env, "ar_bill", b_inv, verified=True)))
    ok(env, _VERIFY, {"type": "ar_bill", "id": b_inv, "action": "verify"}, "审核多行检查应收单")
    undos.insert(0, ("恢复发票行1部门", _undo_detail_dept(env, spec, "AR", a1, old1)))
    undos.insert(0, ("恢复发票行2部门", _undo_detail_dept(env, spec, "AR", a2, old2)))
    _check(rowcount(env, spec, set_detail_dept_sql("AR", a1, m.dep1)) == 1, "改发票行1部门失败")
    _check(rowcount(env, spec, set_detail_dept_sql("AR", a2, m.dep2)) == 1, "改发票行2部门失败")
    refused(
        env,
        _HX,
        {"receipt": {"type": "ar_receipt", "id": r_inv}, "items": [{"type": "sale_invoice", "id": sbvid, "amount": 1.0}]},
        (409, "state_mismatch", "各行的核销规则字段不一致"),
        "iHxRule=1 多行发票规则字段不一致手工核销应 409 拒绝",
    )
    auto = ok(
        env,
        _HXA,
        {
            "flag": "AR",
            "partner": cus,
            "receipt": {"type": "ar_receipt", "id": r_inv},
            "targets": [{"type": "ar_bill", "id": b_inv}, {"type": "sale_invoice", "id": sbvid}],
            "dry_run": True,
        },
        "iHxRule=1 自动核销跳过多行冲突发票并继续配对正常单据",
    )
    plan = auto.get("plan") or []
    sk = auto.get("skipped") or []
    _check(len(plan) == 1 and plan[0]["targets"][0]["id"] == b_inv, f"正常单据仍应配对 {b_inv}: {auto}")
    _check(any(s.get("side") == "target" and s.get("id") == sbvid for s in sk), f"多行冲突发票应记入 skipped: {auto}")
    _check(rowcount(env, spec, set_detail_dept_sql("AR", a1, old1)) == 1, "恢复发票行1部门失败")
    _check(rowcount(env, spec, set_detail_dept_sql("AR", a2, old2)) == 1, "恢复发票行2部门失败")


def _check_ar_sale_inv_positive(env: Env, spec: CaseSpec, undos: list[tuple[str, Undo]], m: _Masters) -> str | None:
    inv = row(env, spec, pick_uniform_sale_inv_sql(env.today))
    if len(inv) < 3 or inv[0] == "":
        return None
    sbvid, cus, dep = int(inv[0]), inv[1], inv[2]
    rid, _ = _new_doc(
        env, "ar_receipt",
        {"cDwCode": cus, "cSSCode": m.ss, "cCode": m.bank_rmb, "cDigest": "规则核销发票正向测试", "cDeptCode": dep},
        [{"cKm": m.ar_rmb, "iAmt": 50.0, "cDepCode": dep}],
    )
    undos.insert(0, (f"删发票正向收款单{rid}", _undo_doc(env, "ar_receipt", rid, verified=True)))
    ok(env, _VERIFY, {"type": "ar_receipt", "id": rid, "action": "verify"}, "审核发票正向收款单")
    ask = {
        "flag": "AR", "partner": cus, "receipt": {"type": "ar_receipt", "id": rid},
        "targets": [{"type": "sale_invoice", "id": sbvid}], "max_amount": 1.0,
    }
    dry = ok(env, _HXA, dict(ask, dry_run=True), "iHxRule=1 销售发票自动核销试算")
    plan = dry.get("plan") or []
    _check(len(plan) == 1 and plan[0]["targets"][0]["id"] == sbvid, f"应匹配销售发票 {sbvid}: {dry}")
    res = ok(env, _HXA, ask, "iHxRule=1 销售发票自动核销执行")
    cno = str((res.get("batches") or [{}])[0].get("cancel_no") or "")
    undos.insert(0, ("取消销售发票自动核销", _undo_hx(env, "AR", cno)))
    _check(cno.startswith("HXAR") and row(env, spec, close_snap_sql(rid))[6] == "49.00", f"销售发票核销回读不符: {res}")
    ok(env, _HXC, {"flag": "AR", "cancel_no": cno}, "取消销售发票自动核销")
    _check(row(env, spec, close_snap_sql(rid))[6] == "50.00", "销售发票取消核销后收款单余额应还原")
    return f"销售发票({sbvid})正向({cno})"


def _run_auto_rule(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    m = _masters(env, spec)
    if m is None or not (m.dep1 and m.dep2):
        return "FAIL", "缺少两个末级部门"
    old_rule = (row(env, spec, acc_opt_sql("AR", "iHxRule")) or ["0"])[0]
    undos: list[tuple[str, Undo]] = []

    def body() -> tuple[str, str]:
        r1, r1_code = _mk_close(env, m, "ar_receipt", 50.0, dep=m.dep1)
        undos.insert(0, ("删收款单dep1", _undo_doc(env, "ar_receipt", r1, verified=True)))
        ok(env, _VERIFY, {"type": "ar_receipt", "id": r1, "action": "verify"}, "审核收款单dep1")
        r2, _ = _mk_close(env, m, "ar_receipt", 50.0, dep=m.dep2)
        undos.insert(0, ("删收款单dep2", _undo_doc(env, "ar_receipt", r2, verified=True)))
        ok(env, _VERIFY, {"type": "ar_receipt", "id": r2, "action": "verify"}, "审核收款单dep2")
        bid, _ = _mk_bill(env, m, m.cus1, 50.0, dep=m.dep2)
        undos.insert(0, ("删应收单dep2", _undo_doc(env, "ar_bill", bid, verified=True)))
        ok(env, _VERIFY, {"type": "ar_bill", "id": bid, "action": "verify"}, "审核应收单dep2")
        _check_merged_guard(env, spec, undos, m, (r1, r1_code, bid))
        _check(rowcount(env, spec, set_acc_opt_sql("AR", "iHxRule", "1")) >= 1, "设置 iHxRule=1 失败")
        undos.insert(0, ("恢复 iHxRule", _undo_opt(env, spec, "AR", "iHxRule", old_rule)))
        refused(
            env,
            _HX,
            {"receipt": {"type": "ar_receipt", "id": r1}, "items": [{"type": "ar_bill", "id": bid, "amount": 50.0}]},
            (409, "state_mismatch", "核销规则字段与收付款单不一致"),
            "iHxRule=1 手工核销跨部门应 409 拒绝",
        )
        _check_r_diff(env, spec, undos, m)
        inv_note = _check_ar_sale_inv_positive(env, spec, undos, m)
        if inv_note is None:
            return "N/A", "账套缺少各行部门一致的未核销本币销售发票正向样本"
        ask = {"flag": "AR", "partner": m.cus1, "targets": [{"type": "ar_bill", "id": bid}]}
        dry = ok(env, _HXA, dict(ask, dry_run=True), "iHxRule=1 自动核销试算")
        plan = dry.get("plan") or []
        _check(len(plan) == 1 and plan[0]["receipt"]["id"] == r2, f"应只匹配 dep2 收款单 {r2}: {plan}")
        res = ok(env, _HXA, ask, "iHxRule=1 自动核销执行")
        cno = str((res.get("batches") or [{}])[0].get("cancel_no") or "")
        undos.insert(0, ("取消自动核销", _undo_hx(env, "AR", cno)))
        _check(row(env, spec, close_snap_sql(r1))[6] == "50.00" and row(env, spec, close_snap_sql(r2))[6] == "0.00", "部门配对余额不符")
        ok(env, _HXC, {"flag": "AR", "cancel_no": cno}, "取消自动核销")
        return "PASS", f"并账守卫 + 多行 r_diff 拒绝/跳过 + {inv_note} + iHxRule=1 应收单 dep2({cno})"

    return _run_guarded(undos, body)


ARAP_EDIT_MORE_OPS = {
    "arap_edit_fx_partner": _run_edit_fx_partner,
    "arap_refund_writeoff": _run_refund_writeoff,
    "arap_cancel_ext": _run_cancel_ext,
    "arap_auto_rule": _run_auto_rule,
}


def arap_edit_more_cases() -> list[CaseSpec]:
    specs = (
        ("arap-edit-fx-partner", "收付款单改单位币种汇率与两行应收单行外币及全行单位同步", "arap_edit_fx_partner",
         ("w:ar_receipt", "w:ar_bill"), (_CREATE, _UPDATE, _DELETE)),
        ("arap-refund-writeoff", "客户退款单手工与自动核销红字应收单及取消逐列还原", "arap_refund_writeoff",
         ("w:ar_refund", "w:ar_bill"), (_CREATE, _VERIFY, _DELETE, _HX, _HXA, _HXC)),
        ("arap-writeoff-cancel-ext", "取消核销（结账拒绝、合同拒绝、bAR2Cancel=1 删行还原）", "arap_cancel_ext",
         ("w:ar_receipt", "w:ar_bill", "acc:opt"), (_CREATE, _VERIFY, _DELETE, _HX, _HXC)),
        ("arap-writeoff-auto-rule", "iHxRule=1 手工跨部门拒绝与自动核销按部门匹配", "arap_auto_rule",
         ("w:ar_receipt", "w:ar_bill", "acc:opt"), (_CREATE, _VERIFY, _DELETE, _HX, _HXA, _HXC)),
    )
    return [
        CaseSpec(
            name, title, (), (Step("custom", sql_name=op, id_from="none"),), True,
            optional=True, tags=frozenset(tags + ("period:close",)), routes=routes,
        )
        for name, title, op, tags, routes in specs
    ]
