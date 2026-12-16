"""正负混行销售发票（同存货、不同存货净零）与正负混行采购发票现场造票、制单、比对与清理。"""

from __future__ import annotations

from co.e2e.casespec import arap_gl_edit_mixed_sql as mq
from co.e2e.casespec.stock_plus import _Fail, _Run

_ARAP_VOUCHER = "/v1/arap/voucher"
_ARAP_DROP = "/v1/arap/voucher/delete"
_ARAP_REDO = "/v1/arap/voucher/redo"
_VERIFY = "/v1/vouchers/verify"


def _expect_err(run: _Run, route: str, body: dict, want: tuple[int, str], what: str) -> dict:
    status, code = want
    st, got = run.send(route, body)
    if st != status or got.get("code") != code:
        raise _Fail(f"{what}应返回 {status} {code}，实际 {st} {got.get('code')} ({got.get('message')})")
    return got


def _cleanup_sale(run: _Run, sbv: int, pz: str, verified: bool) -> None:
    if pz:
        run.ok(_ARAP_DROP, {"flag": "AR", "pz_id": pz}, f"取消测试销售发票 {sbv} 制单")
    if verified:
        run.ok(_VERIFY, {"type": "sale_invoice", "id": sbv, "action": "arap_unverify"}, f"应收弃审测试销售发票 {sbv}")
    run.cell(mq.delete_cloned_sale_sql(sbv))


def _run_same_inv(run: _Run, ref_sbv: int, ref_pz: str) -> str:
    """按 U8 同存货混行样本克隆发票，应收审核、制单并与 U8 样本逐列比对。"""
    sbv_s = run.cell(mq.clone_sale_invoice_sql(ref_sbv, run.env.today, "E2EMIX1_", 0))
    if not sbv_s.isdigit():
        raise _Fail(f"克隆同存货混行发票失败：{sbv_s}")
    sbv = int(sbv_s)
    pz = ""
    verified = False
    try:
        ask = {"flag": "AR", "type": "sale_invoice", "id": sbv, "voucher_date": run.env.today}
        _expect_err(run, _ARAP_VOUCHER, ask, (409, "state_mismatch"), "未应收审核混行发票直接制单")
        dry = run.ok(_ARAP_VOUCHER, {**ask, "dry_run": True, "with_arap_verify": True}, "预演同存货混行发票制单")
        dry_v = (dry.get("detail") or {}).get("voucher") or {}
        if dry.get("dry_run") is not True or dry_v.get("arap_verify_simulated") != [sbv]:
            raise _Fail("同存货混行发票预演未返回 dry_run / arap_verify_simulated")
        run.ok(_VERIFY, {"type": "sale_invoice", "id": sbv, "action": "arap_verify"}, "同存货混行发票应收审核")
        verified = True
        made = run.ok(_ARAP_VOUCHER, ask, "同存货混行发票制单")
        pz = str(made.get("pz_id") or "")
        got_lines = run.cells(mq.voucher_lines_sql(pz))
        ref_lines = run.cells(mq.voucher_lines_sql(ref_pz))
        if got_lines != ref_lines:
            raise _Fail(f"同存货混行凭证 {pz} 与样本 {ref_pz} 不一致：{got_lines} != {ref_lines}")
        details = run.cells(mq.ar_detail_state_sql(pz))
        if not details or any(row != "1|1|1|1|1|1" for row in details):
            raise _Fail(f"同存货混行凭证 {pz} 的 Ar_Detail 回写异常：{details}")
        return f"同存货 {sbv}→{pz} 与 U8 样本 {ref_pz} 逐列一致（{len(got_lines)} 行，{len(details)} 条明细 ino_id=1）"
    finally:
        _cleanup_sale(run, sbv, pz, verified)


def _run_net_zero(run: _Run, ref_sbv: int, ref_pz: str, inv1: str, inv2: str) -> str:
    """造不同存货净零混行发票（-1000/+1000），核对无借方行、贷方红字负数量、Ar_Detail ino_id=0 及重做拒绝。"""
    ref_lines = run.cells(mq.voucher_lines_sql(ref_pz))
    income_code = next((ln.split("|")[1] for ln in ref_lines if ln.split("|")[5] == inv1), "")
    if not income_code:
        raise _Fail(f"样本 {ref_pz} 未查到存货 {inv1} 对应的收入科目：{ref_lines}")
    sbv_s = run.cell(mq.clone_sale_netzero_sql(ref_sbv, inv1, inv2, run.env.today, "E2EMIX0_"))
    if not sbv_s.isdigit():
        raise _Fail(f"克隆净零混行发票失败：{sbv_s}")
    sbv = int(sbv_s)
    pz = ""
    verified = False
    try:
        ask = {"flag": "AR", "type": "sale_invoice", "id": sbv, "voucher_date": run.env.today}
        run.ok(_VERIFY, {"type": "sale_invoice", "id": sbv, "action": "arap_verify"}, "净零混行发票应收审核")
        verified = True
        dry = run.ok(_ARAP_VOUCHER, {**ask, "dry_run": True}, "预演净零混行发票制单")
        if dry.get("dry_run") is not True:
            raise _Fail("净零混行发票预演未返回 dry_run=true")
        made = run.ok(_ARAP_VOUCHER, ask, "净零混行发票制单")
        pz = str(made.get("pz_id") or "")
        got_lines = run.cells(mq.voucher_lines_sql(pz))
        want = [
            f"1|{income_code}|0.00|-1000.00|-100.0000|{inv1}|1|! AR AP #",
            f"2|{income_code}|0.00|1000.00|100.0000|{inv2}|1|! AR AP #",
        ]
        if got_lines != want:
            raise _Fail(f"净零混行凭证 {pz} 分录不符：{got_lines} != {want}")
        details = run.cells(mq.ar_detail_state_sql(pz))
        if len(details) != 2 or any(row != "0|1|1|1|1|1" for row in details):
            raise _Fail(f"净零混行凭证 {pz} 的 Ar_Detail 回写异常：{details}")
        redo_err = _expect_err(
            run,
            _ARAP_REDO,
            {"flag": "AR", "type": "sale_invoice", "pz_id": pz, "dry_run": True},
            (409, "state_mismatch"),
            "净零混行凭证重做",
        )
        if "切分不开" not in str(redo_err.get("message") or ""):
            raise _Fail(f"净零混行凭证重做拒绝消息不符：{redo_err.get('message')}")
        return f"不同存货净零 {sbv}→{pz}（2 条贷方分录 ±1000/±100，无借方行，ino_id=0，重做 409）"
    finally:
        _cleanup_sale(run, sbv, pz, verified)


def body_mixed_sign_sale(run: _Run) -> tuple[str, str]:
    """现场造同存货与不同存货净零两张正负混行销售发票，制单并与 U8 样本规则逐列比对。"""
    ref_cell = run.cell(mq.mixed_sale_ref_sql())
    if ref_cell.count("|") < 2:
        return "N/A", "账套挑不到已由 U8 制单的同存货正负混行销售发票样本"
    ref_sbv_s, ref_pz, inv1 = ref_cell.split("|", 2)
    inv2 = run.cell(mq.sibling_inv_sql(inv1))
    if not inv2:
        return "N/A", f"账套挑不到与存货 {inv1} 同分类的第二个可销售存货"
    note1 = _run_same_inv(run, int(ref_sbv_s), ref_pz)
    note2 = _run_net_zero(run, int(ref_sbv_s), ref_pz, inv1, inv2)
    return "PASS", f"{note1}；{note2}"


def run_cloned_red_sale(run: _Run, ref_sbv: int) -> str:
    """序时控制阻止在旧日期还原时，克隆一张全红字销售发票并完成制单与清理。"""
    sbv_s = run.cell(mq.clone_sale_invoice_sql(ref_sbv, run.env.today, "E2ERED_", 1))
    if not sbv_s.isdigit():
        raise _Fail(f"克隆红字销售发票失败：{sbv_s}")
    sbv = int(sbv_s)
    pz = ""
    verified = False
    try:
        ask = {"flag": "AR", "type": "sale_invoice", "id": sbv, "voucher_date": run.env.today}
        run.ok(_VERIFY, {"type": "sale_invoice", "id": sbv, "action": "arap_verify"}, "红字克隆发票应收审核")
        verified = True
        dry = run.ok(_ARAP_VOUCHER, {**ask, "dry_run": True}, "预演红字克隆发票制单")
        if dry.get("dry_run") is not True:
            raise _Fail("红字克隆发票预演未返回 dry_run=true")
        made = run.ok(_ARAP_VOUCHER, ask, "红字克隆发票制单")
        pz = str(made.get("pz_id") or "")
        if not any(float(ln.get("debit") or 0) < 0 for ln in made.get("lines") or []):
            raise _Fail(f"红字克隆发票制单 {pz} 未记红字负数分录")
        return f"红字销售发票（克隆 {sbv}）制单 {pz} 并清理"
    finally:
        _cleanup_sale(run, sbv, pz, verified)


def run_cloned_mixed_ap(run: _Run) -> str:
    """若账套有 U8 正负混行采购发票样本，则克隆 1 正 1 负两行并验证 AP 混行制单与回写。"""
    ref = run.cell(mq.mixed_ap_ref_sql())
    if "|" not in ref:
        return ""
    ref_pbv_s, ref_pz = ref.split("|", 1)
    pbv_s = run.cell(mq.clone_ap_mixed_sql(int(ref_pbv_s), run.env.today, "E2EAPMIX_"))
    if not pbv_s.isdigit():
        raise _Fail(f"克隆混行采购发票失败：{pbv_s}")
    pbv = int(pbv_s)
    pz = ""
    verified = False
    try:
        ask = {"flag": "AP", "type": "purchase_invoice", "id": pbv, "voucher_date": run.env.today}
        run.ok(_VERIFY, {"type": "purchase_invoice", "id": pbv, "action": "arap_verify"}, "混行采购发票应付审核")
        verified = True
        dry = run.ok(_ARAP_VOUCHER, {**ask, "dry_run": True}, "预演混行采购发票制单")
        if dry.get("dry_run") is not True:
            raise _Fail("混行采购发票预演未返回 dry_run=true")
        made = run.ok(_ARAP_VOUCHER, ask, "混行采购发票制单")
        pz = str(made.get("pz_id") or "")
        got_lines = run.cells(mq.voucher_lines_sql(pz))
        ref_lines = run.cells(mq.voucher_lines_sql(ref_pz))
        got_shape = [(ln.split("|")[1], ln.split("|")[6], ln.split("|")[7]) for ln in got_lines]
        ref_shape = [(ln.split("|")[1], ln.split("|")[6], ln.split("|")[7]) for ln in ref_lines]
        if got_shape != ref_shape:
            raise _Fail(f"混行采购发票凭证 {pz} 结构与样本 {ref_pz} 不符：{got_shape} != {ref_shape}")
        if run.cell(mq.ap_detail_ino_bad_sql(pz)) != "0":
            raise _Fail(f"混行采购发票凭证 {pz} 的 Ap_Detail.ino_id 未对齐")
        return f"混行采购发票 {pbv}→{pz} 与样本 {ref_pz} 结构一致（{len(got_lines)} 行）"
    finally:
        if pz:
            run.ok(_ARAP_DROP, {"flag": "AP", "pz_id": pz}, f"取消混行采购发票 {pbv} 制单")
        if verified:
            run.ok(_VERIFY, {"type": "purchase_invoice", "id": pbv, "action": "arap_unverify"}, f"应付弃审混行采购发票 {pbv}")
        run.cell(mq.delete_cloned_ap_sql(pbv))
