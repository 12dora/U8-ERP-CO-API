"""应付核销规则（AP AccInformation.iHxRule != 0）端到端用例。

全部用例动态挑档案、自建单据并在结束或失败时清理（AccInformation 选项在 finally 恢复）：
- ap-writeoff-auto-rule：AP `iHxRule=3`（部门 + 业务员组合掩码）下手工核销跨部门/同部门跨业务员 409 拒绝、
  多行采购发票 `r_diff` 手工 409 与自动跳过记入 `skipped`、采购发票正向核销与取消、自动核销精确匹配 `dep2+per2`（其余不动）+ 取消还原。
- ap-writeoff-rule-refuse：AP `iHxRule=32`（U8 应付不支持的位）409 拒绝。
"""

from __future__ import annotations

from dataclasses import dataclass

from co.e2e import subjects
from co.e2e.account_values import HOME_SQL
from co.e2e.casespec.arap_edit_more import (
    _check,
    _run_guarded,
    _undo_detail_dept,
    _undo_doc,
    _undo_hx,
    _undo_opt,
    _year,
)
from co.e2e.casespec.arap_edit_more_sql import (
    NULL_MARK,
    _esc,
    acc_opt_sql,
    bill_remain_sql,
    close_snap_sql,
    set_acc_opt_sql,
    set_detail_dept_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import Undo, ok, refused, row, rowcount
from co.e2e.casespec.model import CaseSpec, Step

_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_HX = "/v1/arap/writeoff"
_HXC = "/v1/arap/writeoff/cancel"
_HXA = "/v1/arap/writeoff/auto"


@dataclass(frozen=True)
class _ApMasters:
    ven: str
    dep1: str
    dep2: str
    per1: str
    per2: str
    ss: str
    bank_rmb: str
    ap_rmb: str
    exp_rmb: str


def _ap_masters_sql(year: int) -> str:
    y = int(year)
    plain = "AND ISNULL(bperson,0)=0 AND ISNULL(bdept,0)=0 AND ISNULL(bitem,0)=0 AND ISNULL(cass_item,N'')=N''"
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        "ISNULL((SELECT TOP 1 v.cVenCode FROM Vendor v WHERE v.dEndDate IS NULL "
        "ORDER BY (SELECT COUNT(*) FROM Ap_CloseBill h INNER JOIN Ap_CloseBills b ON b.iID=h.iID "
        "WHERE h.cFlag=N'AP' AND h.cDwCode=v.cVenCode AND b.iRAmt_f>0) ASC, v.cVenCode ASC),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cDepCode FROM Department WHERE bDepEnd=1 ORDER BY cDepCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cDepCode FROM Department WHERE bDepEnd=1 "
        "AND cDepCode>(SELECT TOP 1 cDepCode FROM Department WHERE bDepEnd=1 ORDER BY cDepCode) "
        "ORDER BY cDepCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cPersonCode FROM Person ORDER BY cPersonCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cPersonCode FROM Person "
        "WHERE cPersonCode>(SELECT TOP 1 cPersonCode FROM Person ORDER BY cPersonCode) "
        "ORDER BY cPersonCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cSSCode FROM SettleStyle ORDER BY cSSCode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND (ISNULL(bbank,0)=1 OR ISNULL(bcash,0)=1) "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} AND ISNULL(bcus,0)=0 AND ISNULL(bsup,0)=0 ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND ISNULL(bsup,0)=1 "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND {subjects.EXPENSE_OR_COST.filter('code')} "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} AND ISNULL(bcus,0)=0 AND ISNULL(bsup,0)=0 "
        f"ORDER BY {subjects.EXPENSE_OR_COST.order('code')}),N'') AS v;\n"
    )


def _pick_multiline_pur_inv_sql(today: str) -> str:
    """挑一张已应付审核、非审批流、无网络锁、本币、日期不晚于 today、有正余额且至少 2 条原始往来行的采购发票。"""
    day = _esc(today)
    return (
        "SET NOCOUNT ON;\n"
        "WITH o1 AS ("
        "SELECT d.cCoVouchType AS t, d.cCoVouchID AS c, d.cDwCode AS dw, ISNULL(d.iBVid,0) AS l, "
        "SUM(ISNULL(d.iCAmount_f,0)-ISNULL(d.iDAmount_f,0)) AS v, "
        "SUM(CASE WHEN d.cProcStyle=d.cVouchType THEN 1 ELSE 0 END) AS orig_cnt, "
        "MIN(CASE WHEN d.cProcStyle=d.cVouchType THEN d.Auto_ID END) AS a1, "
        "MAX(CASE WHEN d.cProcStyle=d.cVouchType THEN d.Auto_ID END) AS a2 "
        "FROM Ap_Detail d WHERE d.cFlag=N'AP' AND d.iFlag<3 AND d.cCoVouchType IN (N'01',N'02') "
        "GROUP BY d.cCoVouchType, d.cCoVouchID, d.cDwCode, ISNULL(d.iBVid,0)), "
        "o AS ("
        "SELECT t, c, dw, SUM(v) AS bal, MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END) AS lp, "
        "SUM(orig_cnt) AS oc, MIN(a1) AS a1, MAX(a2) AS a2 "
        "FROM o1 GROUP BY t, c, dw HAVING SUM(v)>0 AND MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END)>0 AND SUM(orig_cnt)>=2) "
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), h.PBVID) + N'|' + RTRIM(o.dw) + N'|' + "
        "CONVERT(varchar(20), o.a1) + N'|' + CONVERT(varchar(20), o.a2) + N'|' + "
        f"CASE WHEN d1.cDeptCode IS NULL THEN N'{NULL_MARK}' ELSE RTRIM(d1.cDeptCode) END + N'|' + "
        f"CASE WHEN d2.cDeptCode IS NULL THEN N'{NULL_MARK}' ELSE RTRIM(d2.cDeptCode) END AS v "
        "FROM o INNER JOIN PurBillVouch h ON h.cPBVBillType=o.t AND h.cPBVCode=o.c "
        "INNER JOIN Ap_Detail d1 ON d1.Auto_ID=o.a1 INNER JOIN Ap_Detail d2 ON d2.Auto_ID=o.a2 "
        "WHERE LTRIM(RTRIM(ISNULL(h.cPBVVerifier,N'')))<>N'' AND ISNULL(h.IsWfControlled,0)=0 AND ISNULL(h.iNetLock,0)=0 "
        f"AND ISNULL(h.cexch_name,N'') IN (N'',{HOME_SQL}) AND ISNULL(h.cExchRate,1)=1 "
        f"AND h.dPBVDate<=CAST(CONVERT(date, N'{day}', 23) AS datetime) ORDER BY h.PBVID DESC;\n"
    )


def _pick_uniform_pur_inv_sql(today: str) -> str:
    """挑一张各原始往来行部门与业务员一致、余额 >= 1 的已审本币采购发票（优先部门与业务员均非空）。"""
    day = _esc(today)
    return (
        "SET NOCOUNT ON;\n"
        "WITH o1 AS ("
        "SELECT d.cCoVouchType AS t, d.cCoVouchID AS c, d.cDwCode AS dw, ISNULL(d.iBVid,0) AS l, "
        "SUM(ISNULL(d.iCAmount_f,0)-ISNULL(d.iDAmount_f,0)) AS v, "
        "MIN(CASE WHEN d.cProcStyle=d.cVouchType THEN LTRIM(RTRIM(ISNULL(d.cDeptCode,N''))) END) AS dmin, "
        "MAX(CASE WHEN d.cProcStyle=d.cVouchType THEN LTRIM(RTRIM(ISNULL(d.cDeptCode,N''))) END) AS dmax, "
        "MIN(CASE WHEN d.cProcStyle=d.cVouchType THEN LTRIM(RTRIM(ISNULL(d.cPerson,N''))) END) AS pmin, "
        "MAX(CASE WHEN d.cProcStyle=d.cVouchType THEN LTRIM(RTRIM(ISNULL(d.cPerson,N''))) END) AS pmax "
        "FROM Ap_Detail d WHERE d.cFlag=N'AP' AND d.iFlag<3 AND d.cCoVouchType IN (N'01',N'02') "
        "GROUP BY d.cCoVouchType, d.cCoVouchID, d.cDwCode, ISNULL(d.iBVid,0)), "
        "o AS ("
        "SELECT t, c, dw, SUM(v) AS bal, MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END) AS lp, "
        "ISNULL(MIN(dmin),N'') AS dmin, ISNULL(MAX(dmax),N'') AS dmax, "
        "ISNULL(MIN(pmin),N'') AS pmin, ISNULL(MAX(pmax),N'') AS pmax "
        "FROM o1 GROUP BY t, c, dw HAVING SUM(v)>=1 AND MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END)>0 "
        "AND ISNULL(MIN(dmin),N'')=ISNULL(MAX(dmax),N'') AND ISNULL(MIN(pmin),N'')=ISNULL(MAX(pmax),N'')) "
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), h.PBVID) + N'|' + RTRIM(o.dw) + N'|' + o.dmax + N'|' + o.pmax AS v "
        "FROM o INNER JOIN PurBillVouch h ON h.cPBVBillType=o.t AND h.cPBVCode=o.c "
        "WHERE LTRIM(RTRIM(ISNULL(h.cPBVVerifier,N'')))<>N'' AND ISNULL(h.IsWfControlled,0)=0 AND ISNULL(h.iNetLock,0)=0 "
        f"AND ISNULL(h.cexch_name,N'') IN (N'',{HOME_SQL}) AND ISNULL(h.cExchRate,1)=1 "
        f"AND h.dPBVDate<=CAST(CONVERT(date, N'{day}', 23) AS datetime) "
        "ORDER BY CASE WHEN o.dmax<>N'' AND o.pmax<>N'' THEN 0 WHEN o.dmax<>N'' THEN 1 ELSE 2 END, h.PBVID DESC;\n"
    )


def _masters(env: Env, spec: CaseSpec) -> _ApMasters | None:
    parts = row(env, spec, _ap_masters_sql(_year(env)))
    if len(parts) < 9:
        return None
    m = _ApMasters(*parts[:9])
    return m if all((m.ven, m.dep1, m.dep2, m.per1, m.per2, m.ss, m.bank_rmb, m.ap_rmb, m.exp_rmb)) else None


def _mk_payment(env: Env, undos: list[tuple[str, Undo]], m: _ApMasters, dims: tuple[str, str, str]) -> int:
    dw, dep, per = dims
    head: dict[str, object] = {"cDwCode": dw, "cSSCode": m.ss, "cCode": m.bank_rmb, "cDigest": "应付规则核销测试"}
    line: dict[str, object] = {"cKm": m.ap_rmb, "iAmt": 50.0}
    if dep:
        head["cDeptCode"], line["cDepCode"] = dep, dep
    if per:
        head["cPerson"], line["cPersonCode"] = per, per
    res = ok(env, _CREATE, {"type": "ap_payment", "head": head, "lines": [line]}, "新建付款单")
    doc_id = int(res.get("id") or 0)
    _check(doc_id > 0, f"新建付款单未返回 id: {res}")
    undos.insert(0, (f"删付款单{doc_id}", _undo_doc(env, "ap_payment", doc_id, verified=True)))
    ok(env, _VERIFY, {"type": "ap_payment", "id": doc_id, "action": "verify"}, "审核付款单")
    return doc_id


def _mk_ap_bill(env: Env, undos: list[tuple[str, Undo]], m: _ApMasters, dims: tuple[str, str, str]) -> int:
    dw, dep, per = dims
    head = {"cDwCode": dw, "cCode": m.ap_rmb, "cDigest": "应付规则核销测试", "cDeptCode": dep, "cPerson": per}
    line = {"cCode": m.exp_rmb, "iAmount": 50.0, "cDeptCode": dep, "cPerson": per}
    res = ok(env, _CREATE, {"type": "ap_bill", "head": head, "lines": [line]}, "新建应付单")
    doc_id = int(res.get("id") or 0)
    _check(doc_id > 0, f"新建应付单未返回 id: {res}")
    undos.insert(0, (f"删应付单{doc_id}", _undo_doc(env, "ap_bill", doc_id, verified=True)))
    ok(env, _VERIFY, {"type": "ap_bill", "id": doc_id, "action": "verify"}, "审核应付单")
    return doc_id


def _check_ap_r_diff(env: Env, spec: CaseSpec, undos: list[tuple[str, Undo]], m: _ApMasters) -> str:
    inv = row(env, spec, _pick_multiline_pur_inv_sql(env.today))
    if len(inv) < 6 or inv[0] == "":
        return "无多行采购发票样本"
    pbvid, dw, a1, a2, old1, old2 = int(inv[0]), inv[1], int(inv[2]), int(inv[3]), inv[4], inv[5]
    p_inv = _mk_payment(env, undos, m, (dw, m.dep1, m.per1))
    b_inv = _mk_ap_bill(env, undos, m, (dw, m.dep1, m.per1))
    undos.insert(0, ("恢复采购发票行1部门", _undo_detail_dept(env, spec, "AP", a1, old1)))
    undos.insert(0, ("恢复采购发票行2部门", _undo_detail_dept(env, spec, "AP", a2, old2)))
    _check(rowcount(env, spec, set_detail_dept_sql("AP", a1, m.dep1)) == 1, "改采购发票行1部门失败")
    _check(rowcount(env, spec, set_detail_dept_sql("AP", a2, m.dep2)) == 1, "改采购发票行2部门失败")
    refused(
        env, _HX, {"receipt": {"type": "ap_payment", "id": p_inv}, "items": [{"type": "purchase_invoice", "id": pbvid, "amount": 1.0}]},
        (409, "state_mismatch", "各行的核销规则字段不一致"), "AP 多行采购发票规则冲突手工核销应 409",
    )
    auto = ok(
        env, _HXA,
        {
            "flag": "AP", "partner": dw, "receipt": {"type": "ap_payment", "id": p_inv},
            "targets": [{"type": "ap_bill", "id": b_inv}, {"type": "purchase_invoice", "id": pbvid}], "dry_run": True,
        },
        "AP 自动核销跳过多行规则冲突采购发票并继续配对应付单",
    )
    plan, sk = auto.get("plan") or [], auto.get("skipped") or []
    _check(len(plan) == 1 and plan[0]["targets"][0]["id"] == b_inv, f"正常应付单应配对 {b_inv}: {auto}")
    _check(any(s.get("side") == "target" and s.get("id") == pbvid for s in sk), f"多行冲突采购发票应记入 skipped: {auto}")
    _check(rowcount(env, spec, set_detail_dept_sql("AP", a1, old1)) == 1, "恢复采购发票行1部门失败")
    _check(rowcount(env, spec, set_detail_dept_sql("AP", a2, old2)) == 1, "恢复采购发票行2部门失败")
    return f"多行采购发票({pbvid}) r_diff 拒绝/跳过"


def _check_ap_pur_inv_positive(env: Env, spec: CaseSpec, undos: list[tuple[str, Undo]], m: _ApMasters) -> str | None:
    inv = row(env, spec, _pick_uniform_pur_inv_sql(env.today))
    if len(inv) < 4 or inv[0] == "":
        return None
    pbvid, dw, dep, per = int(inv[0]), inv[1], inv[2], inv[3]
    p_ok = _mk_payment(env, undos, m, (dw, dep, per))
    ask = {
        "flag": "AP", "partner": dw, "receipt": {"type": "ap_payment", "id": p_ok},
        "targets": [{"type": "purchase_invoice", "id": pbvid}], "max_amount": 1.0,
    }
    dry = ok(env, _HXA, dict(ask, dry_run=True), "AP iHxRule=3 采购发票自动核销试算")
    plan = dry.get("plan") or []
    _check(len(plan) == 1 and plan[0]["targets"][0]["id"] == pbvid, f"应匹配采购发票 {pbvid}: {dry}")
    res = ok(env, _HXA, ask, "AP iHxRule=3 采购发票自动核销执行")
    cno = str((res.get("batches") or [{}])[0].get("cancel_no") or "")
    undos.insert(0, ("取消采购发票自动核销", _undo_hx(env, "AP", cno)))
    _check(cno.startswith("HXAP") and row(env, spec, close_snap_sql(p_ok))[6] == "49.00", f"采购发票核销回读不符: {res}")
    ok(env, _HXC, {"flag": "AP", "cancel_no": cno}, "取消采购发票自动核销")
    _check(row(env, spec, close_snap_sql(p_ok))[6] == "50.00", "采购发票取消核销后付款单余额应还原")
    return f"采购发票({pbvid})正向({cno})"


def _run_ap_auto_rule(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    m = _masters(env, spec)
    if m is None:
        return "N/A", "缺少应付或部门/业务员基础档案"
    old_rule = (row(env, spec, acc_opt_sql("AP", "iHxRule")) or ["0"])[0]
    undos: list[tuple[str, Undo]] = []

    def body() -> tuple[str, str]:
        p1 = _mk_payment(env, undos, m, (m.ven, m.dep1, m.per1))
        p2 = _mk_payment(env, undos, m, (m.ven, m.dep2, m.per2))
        p3 = _mk_payment(env, undos, m, (m.ven, m.dep2, m.per1))
        bid = _mk_ap_bill(env, undos, m, (m.ven, m.dep2, m.per2))
        _check(rowcount(env, spec, set_acc_opt_sql("AP", "iHxRule", "3")) >= 1, "设置 AP iHxRule=3 失败")
        undos.insert(0, ("恢复 AP iHxRule", _undo_opt(env, spec, "AP", "iHxRule", old_rule)))
        refused(
            env, _HX, {"receipt": {"type": "ap_payment", "id": p1}, "items": [{"type": "ap_bill", "id": bid, "amount": 50.0}]},
            (409, "state_mismatch", "核销规则字段与收付款单不一致"), "AP iHxRule=3 跨部门业务员手工核销应 409",
        )
        refused(
            env, _HX, {"receipt": {"type": "ap_payment", "id": p3}, "items": [{"type": "ap_bill", "id": bid, "amount": 50.0}]},
            (409, "state_mismatch", "核销规则字段与收付款单不一致"), "AP iHxRule=3 同部门跨业务员手工核销应 409",
        )
        rdiff_note = _check_ap_r_diff(env, spec, undos, m)
        inv_note = _check_ap_pur_inv_positive(env, spec, undos, m)
        if inv_note is None:
            return "N/A", "账套缺少各行规则一致的未核销本币采购发票正向样本"
        ask = {"flag": "AP", "partner": m.ven, "targets": [{"type": "ap_bill", "id": bid}]}
        dry = ok(env, _HXA, dict(ask, dry_run=True), "AP iHxRule=3 自动核销试算")
        plan = dry.get("plan") or []
        _check(len(plan) == 1 and plan[0]["receipt"]["id"] == p2, f"应只匹配 dep2+per2 付款单 {p2}: {plan}")
        res = ok(env, _HXA, ask, "AP iHxRule=3 自动核销执行")
        cno = str((res.get("batches") or [{}])[0].get("cancel_no") or "")
        undos.insert(0, ("取消 AP 自动核销", _undo_hx(env, "AP", cno)))
        _check(cno.startswith("HXAP"), f"应付核销号前缀应为 HXAP: {cno}")
        _check(row(env, spec, close_snap_sql(p1))[6] == "50.00" and row(env, spec, close_snap_sql(p3))[6] == "50.00", "不匹配付款单余额不应变化")
        _check(row(env, spec, close_snap_sql(p2))[6] == "0.00" and row(env, spec, bill_remain_sql(bid)) == ["0.00", "0.00"], "匹配付款单与应付单应归零")
        ok(env, _HXC, {"flag": "AP", "cancel_no": cno}, "取消 AP 自动核销")
        _check(row(env, spec, close_snap_sql(p2))[6] == "50.00" and row(env, spec, bill_remain_sql(bid)) == ["50.00", "50.00"], "取消后余额应还原")
        return "PASS", f"AP iHxRule=3 组合掩码精确匹配({cno})、不匹配拒绝 + {inv_note} + {rdiff_note}"

    return _run_guarded(undos, body)


def _run_ap_rule_refuse(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    m = _masters(env, spec)
    if m is None:
        return "N/A", "缺少应付基础档案"
    old_rule = (row(env, spec, acc_opt_sql("AP", "iHxRule")) or ["0"])[0]
    undos: list[tuple[str, Undo]] = []

    def body() -> tuple[str, str]:
        _check(rowcount(env, spec, set_acc_opt_sql("AP", "iHxRule", "32")) == 1, "设置 AP iHxRule=32 失败")
        undos.insert(0, ("恢复 AP iHxRule", _undo_opt(env, spec, "AP", "iHxRule", old_rule)))
        refused(
            env, _HXA, {"flag": "AP", "partner": m.ven, "dry_run": True},
            (409, "state_mismatch", "含 U8 应付不支持的条件"), "AP iHxRule=32 应保持 409 拒绝",
        )
        return "PASS", "AP iHxRule=32 409 拒绝"

    return _run_guarded(undos, body)


ARAP_AP_RULE_OPS = {
    "ap_auto_rule": _run_ap_auto_rule,
    "ap_rule_refuse": _run_ap_rule_refuse,
}


def arap_ap_rule_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            "ap-writeoff-auto-rule",
            "应付 iHxRule=3（部门+业务员）手工跨规则拒绝、多行采购发票跳过与自动核销精确匹配",
            (),
            (Step("custom", sql_name="ap_auto_rule", id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("w:ap_payment", "w:ap_bill", "acc:opt", "period:close")),
            routes=(_CREATE, _VERIFY, _DELETE, _HX, _HXA, _HXC),
        ),
        CaseSpec(
            "ap-writeoff-rule-refuse",
            "应付 iHxRule=32（U8 应付不支持的位）自动核销 409 拒绝",
            (),
            (Step("custom", sql_name="ap_rule_refuse", id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("acc:opt", "period:close")),
            routes=(_HXA,),
        ),
    ]
