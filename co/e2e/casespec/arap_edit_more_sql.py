"""应收应付写入扩展端到端用例的动态挑单与回读 SQL。

不硬编码任何账套号、往来单位、单据号或金额；全部按账套当前档案与未结账期间动态挑选。
所有查询以 SET NOCOUNT ON + SELECT N'ROW:' + ... 输出，配合 flip_util.row / rowcount。
"""

from __future__ import annotations

from co.e2e import subjects
from co.e2e.account_values import HOME_SQL, literal


NULL_MARK = "__NULL__"


def _esc(text: str) -> str:
    return text.replace("'", "''")


def masters_sql(year: int, fx: str) -> str:
    """挑 2 客户、1 供应商、2 部门、结算方式、外币名、本/外币银行与应收/应付科目、收入科目。"""
    y = int(year)
    fx_cur = literal(fx)
    plain = "AND ISNULL(bperson,0)=0 AND ISNULL(bdept,0)=0 AND ISNULL(bitem,0)=0 AND ISNULL(cass_item,N'')=N''"
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        "ISNULL((SELECT TOP 1 cCusCode FROM Customer WHERE dEndDate IS NULL ORDER BY cCusCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cCusCode FROM Customer WHERE dEndDate IS NULL "
        "AND cCusCode>(SELECT TOP 1 cCusCode FROM Customer WHERE dEndDate IS NULL ORDER BY cCusCode) "
        "ORDER BY cCusCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cVenCode FROM Vendor WHERE dEndDate IS NULL ORDER BY cVenCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cDepCode FROM Department WHERE bDepEnd=1 ORDER BY cDepCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cDepCode FROM Department WHERE bDepEnd=1 "
        "AND cDepCode>(SELECT TOP 1 cDepCode FROM Department WHERE bDepEnd=1 ORDER BY cDepCode) "
        "ORDER BY cDepCode),N'') + N'|' + "
        "ISNULL((SELECT TOP 1 cSSCode FROM SettleStyle ORDER BY cSSCode),N'') + N'|' + "
        f"ISNULL({fx_cur},N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND (ISNULL(bbank,0)=1 OR ISNULL(bcash,0)=1) "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} AND ISNULL(bcus,0)=0 AND ISNULL(bsup,0)=0 ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND (ISNULL(bbank,0)=1 OR ISNULL(bcash,0)=1) "
        f"AND ISNULL(cexch_name,N'')={fx_cur} {plain} ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND ISNULL(bcus,0)=1 "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND ISNULL(bcus,0)=1 "
        f"AND ISNULL(cexch_name,N'')={fx_cur} {plain} ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND ISNULL(bsup,0)=1 "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} ORDER BY ccode),N'') + N'|' + "
        f"ISNULL((SELECT TOP 1 ccode FROM code WHERE iyear={y} AND bend=1 AND {subjects.PROFIT_LOSS.filter('code')} "
        f"AND ISNULL(cexch_name,N'') IN (N'',{HOME_SQL}) {plain} AND ISNULL(bcus,0)=0 AND ISNULL(bsup,0)=0 "
        f"ORDER BY {subjects.PROFIT_LOSS.order('code')}),N'') + N'|' + "
        f"ISNULL({HOME_SQL},N'') AS v;\n"
    )


def close_snap_sql(doc_id: int) -> str:
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        "RTRIM(ISNULL(h.cDwCode,N'')) + N'|' + RTRIM(ISNULL(b.cCusVen,N'')) + N'|' + "
        "RTRIM(ISNULL(h.cexch_name,N'')) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,4), ISNULL(h.iExchRate,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(h.iAmount,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(h.iAmount_f,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(b.iRAmt_f,0))) + N'|' + "
        "CONVERT(varchar(20), b.ID) + N'|' + RTRIM(ISNULL(h.cNatBank,N'')) + N'|' + "
        "RTRIM(ISNULL(b.cStageCode,N'')) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(b.iRAmt,0))) + N'|' + "
        "RTRIM(ISNULL(h.cCancelMan,N'')) AS v "
        f"FROM Ap_CloseBill h INNER JOIN Ap_CloseBills b ON b.iID=h.iID WHERE h.iID={int(doc_id)};\n"
    )


def bill_snap_sql(doc_id: int) -> str:
    return (
        "SET NOCOUNT ON;\nSELECT TOP 1 N'ROW:' + "
        "RTRIM(ISNULL(h.cDwCode,N'')) + N'|' + RTRIM(ISNULL(b.cDwCode,N'')) + N'|' + "
        "RTRIM(ISNULL(h.cexch_name,N'')) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(h.iAmount,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(h.iAmount_f,0))) + N'|' + "
        "RTRIM(ISNULL(b.cexch_name,N'')) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,4), ISNULL(b.iExchRate,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(b.iAmount,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(b.iAmount_f,0))) + N'|' + "
        "CONVERT(varchar(20), b.Auto_ID) AS v "
        f"FROM Ap_Vouch h INNER JOIN Ap_Vouchs b ON b.cLink=h.cLink WHERE h.Auto_ID={int(doc_id)} ORDER BY b.Auto_ID ASC;\n"
    )


def bill_lines_dw_sql(doc_id: int, want_dw: str) -> str:
    """回读应收单总行数与 cDwCode 等于 want_dw 的行数，校验表头改单位是否同步全部未删除表体行。"""
    dw = _esc(want_dw)
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) + N'|' + "
        f"CONVERT(varchar(10), SUM(CASE WHEN RTRIM(ISNULL(b.cDwCode,N''))=N'{dw}' THEN 1 ELSE 0 END)) AS v "
        f"FROM Ap_Vouch h INNER JOIN Ap_Vouchs b ON b.cLink=h.cLink WHERE h.Auto_ID={int(doc_id)};\n"
    )


def closed_9p_sql(flag: str, year: int) -> str:
    """挑一个已结账期间且未制单的 9P 核销号。"""
    tbl = "Ap_Detail" if flag == "AP" else "Ar_Detail"
    col = "bflag_AP" if flag == "AP" else "bflag_AR"
    f = _esc(flag)
    return (
        f"SET NOCOUNT ON;\nSELECT TOP 1 N'ROW:' + RTRIM(d.cCancelNo) AS v FROM {tbl} d "
        f"INNER JOIN GL_mend m ON m.iyear={int(year)} AND m.iperiod=d.iPeriod AND ISNULL(m.{col},0)<>0 "
        f"WHERE d.cFlag=N'{f}' AND d.cProcStyle=N'9P' AND d.cCancelNo LIKE N'HX{f}%' "
        f"AND d.dRegDate>=CAST('{int(year)}-01-01' AS datetime) AND d.dRegDate<CAST('{int(year) + 1}-01-01' AS datetime) "
        f"AND NOT EXISTS (SELECT 1 FROM {tbl} x WHERE x.cFlag=N'{f}' AND x.cProcStyle=N'9P' "
        "AND x.cCancelNo=d.cCancelNo AND ISNULL(x.cPZid,N'')<>N'') "
        "ORDER BY d.Auto_ID DESC;\n"
    )


def acc_opt_sql(sys_id: str, name: str) -> str:
    return (
        f"SET NOCOUNT ON;\nSELECT TOP 1 N'ROW:' + CASE WHEN cValue IS NULL THEN N'{NULL_MARK}' "
        "ELSE LTRIM(RTRIM(cValue)) END AS v FROM dbo.AccInformation "
        f"WHERE cSysID=N'{_esc(sys_id)}' AND cName=N'{_esc(name)}';\n"
    )


def set_acc_opt_sql(sys_id: str, name: str, value: str | None) -> str:
    val = "NULL" if value is None or value == NULL_MARK else f"N'{_esc(value)}'"
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.AccInformation SET cValue={val} "
        f"WHERE cSysID=N'{_esc(sys_id)}' AND cName=N'{_esc(name)}';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def count_9p_sql(flag: str, cancel_no: str) -> str:
    tbl = "Ap_Detail" if flag == "AP" else "Ar_Detail"
    return (
        f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v FROM {tbl} "
        f"WHERE cFlag=N'{_esc(flag)}' AND cProcStyle=N'9P' AND cCancelNo=N'{_esc(cancel_no)}';\n"
    )


def flip_bill_red_sql(doc_id: int) -> str:
    """把本用例新建且未审核的应收单改为红字（bd_c=0、表体 bd_c=1）。"""
    i = int(doc_id)
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE Ap_Vouch SET bd_c=0 WHERE Auto_ID={i} AND ISNULL(cCheckMan,N'')=N'';\n"
        f"UPDATE b SET bd_c=1 FROM Ap_Vouchs b INNER JOIN Ap_Vouch h ON h.cLink=b.cLink "
        f"WHERE h.Auto_ID={i} AND ISNULL(h.cCheckMan,N'')=N'';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def stamp_9p_contract_sql(flag: str, cancel_no: str, contract: str) -> str:
    tbl = "Ap_Detail" if flag == "AP" else "Ar_Detail"
    val = "NULL" if contract == "" else f"N'{_esc(contract)}'"
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE {tbl} SET cContractID={val} "
        f"WHERE cFlag=N'{_esc(flag)}' AND cProcStyle=N'9P' AND cCancelNo=N'{_esc(cancel_no)}';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def stamp_receipt_dw_sql(flag: str, vtype: str, code: str, new_dw: str) -> str:
    """把本用例新建收付款单的往来明细（iFlag<3）cDwCode 改为指定往来单位，模拟并账或恢复。"""
    tbl = "Ap_Detail" if flag == "AP" else "Ar_Detail"
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE {tbl} SET cDwCode=N'{_esc(new_dw)}' "
        f"WHERE cFlag=N'{_esc(flag)}' AND cCoVouchType=N'{_esc(vtype)}' "
        f"AND cCoVouchID=N'{_esc(code)}' AND iFlag<3;\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def pick_multiline_inv_sql(today: str) -> str:
    """挑一张已审核、非审批流、本币、日期不晚于 today、有正余额且至少有 2 条原始往来明细行的销售发票。"""
    day = _esc(today)
    return (
        "SET NOCOUNT ON;\n"
        "WITH o1 AS ("
        "SELECT d.cCoVouchType AS t, d.cCoVouchID AS c, d.cDwCode AS dw, ISNULL(d.iBVid,0) AS l, "
        "SUM(ISNULL(d.iDAmount_f,0)-ISNULL(d.iCAmount_f,0)) AS v, "
        "SUM(CASE WHEN d.cProcStyle=d.cVouchType THEN 1 ELSE 0 END) AS orig_cnt, "
        "MIN(CASE WHEN d.cProcStyle=d.cVouchType THEN d.Auto_ID END) AS a1, "
        "MAX(CASE WHEN d.cProcStyle=d.cVouchType THEN d.Auto_ID END) AS a2 "
        "FROM Ar_Detail d WHERE d.cFlag=N'AR' AND d.iFlag<3 AND d.cCoVouchType IN (N'26',N'27') "
        "GROUP BY d.cCoVouchType, d.cCoVouchID, d.cDwCode, ISNULL(d.iBVid,0)), "
        "o AS ("
        "SELECT t, c, dw, SUM(v) AS bal, MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END) AS lp, "
        "SUM(orig_cnt) AS oc, MIN(a1) AS a1, MAX(a2) AS a2 "
        "FROM o1 GROUP BY t, c, dw HAVING SUM(v)>0 AND MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END)>0 AND SUM(orig_cnt)>=2) "
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + RTRIM(h.cCusCode) + N'|' + "
        "CONVERT(varchar(20), o.a1) + N'|' + CONVERT(varchar(20), o.a2) + N'|' + "
        f"CASE WHEN d1.cDeptCode IS NULL THEN N'{NULL_MARK}' ELSE RTRIM(d1.cDeptCode) END + N'|' + "
        f"CASE WHEN d2.cDeptCode IS NULL THEN N'{NULL_MARK}' ELSE RTRIM(d2.cDeptCode) END AS v "
        "FROM o INNER JOIN SaleBillVouch h ON h.cVouchType=o.t AND h.cSBVCode=o.c AND h.cCusCode=o.dw "
        "INNER JOIN Ar_Detail d1 ON d1.Auto_ID=o.a1 INNER JOIN Ar_Detail d2 ON d2.Auto_ID=o.a2 "
        "WHERE LTRIM(RTRIM(ISNULL(h.cVerifier,N'')))<>N'' AND ISNULL(h.iswfcontrolled,0)=0 "
        f"AND ISNULL(h.cexch_name,N'') IN (N'',{HOME_SQL}) AND ISNULL(h.iExchRate,1)=1 "
        f"AND h.dDate<=CAST(CONVERT(date, N'{day}', 23) AS datetime) ORDER BY h.SBVID DESC;\n"
    )


def pick_uniform_sale_inv_sql(today: str) -> str:
    """挑一张各原始往来行部门一致且非空、余额 >= 1 的已审本币销售发票。"""
    day = _esc(today)
    return (
        "SET NOCOUNT ON;\n"
        "WITH o1 AS ("
        "SELECT d.cCoVouchType AS t, d.cCoVouchID AS c, d.cDwCode AS dw, ISNULL(d.iBVid,0) AS l, "
        "SUM(ISNULL(d.iDAmount_f,0)-ISNULL(d.iCAmount_f,0)) AS v, "
        "MIN(CASE WHEN d.cProcStyle=d.cVouchType THEN LTRIM(RTRIM(ISNULL(d.cDeptCode,N''))) END) AS dep_min, "
        "MAX(CASE WHEN d.cProcStyle=d.cVouchType THEN LTRIM(RTRIM(ISNULL(d.cDeptCode,N''))) END) AS dep_max "
        "FROM Ar_Detail d WHERE d.cFlag=N'AR' AND d.iFlag<3 AND d.cCoVouchType IN (N'26',N'27') "
        "GROUP BY d.cCoVouchType, d.cCoVouchID, d.cDwCode, ISNULL(d.iBVid,0)), "
        "o AS ("
        "SELECT t, c, dw, SUM(v) AS bal, MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END) AS lp, "
        "ISNULL(MIN(dep_min),N'') AS dmin, ISNULL(MAX(dep_max),N'') AS dmax "
        "FROM o1 GROUP BY t, c, dw HAVING SUM(v)>=1 AND MAX(CASE WHEN l>0 AND v>0 THEN l ELSE 0 END)>0 "
        "AND ISNULL(MIN(dep_min),N'')=ISNULL(MAX(dep_max),N'') AND ISNULL(MAX(dep_max),N'')<>N'') "
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + RTRIM(h.cCusCode) + N'|' + o.dmax AS v "
        "FROM o INNER JOIN SaleBillVouch h ON h.cVouchType=o.t AND h.cSBVCode=o.c AND h.cCusCode=o.dw "
        "WHERE LTRIM(RTRIM(ISNULL(h.cVerifier,N'')))<>N'' AND ISNULL(h.iswfcontrolled,0)=0 "
        f"AND ISNULL(h.cexch_name,N'') IN (N'',{HOME_SQL}) AND ISNULL(h.iExchRate,1)=1 "
        f"AND h.dDate<=CAST(CONVERT(date, N'{day}', 23) AS datetime) ORDER BY h.SBVID DESC;\n"
    )


def set_detail_dept_sql(flag: str, auto_id: int, dept: str | None) -> str:
    tbl = "Ap_Detail" if flag == "AP" else "Ar_Detail"
    val = "NULL" if dept is None or dept == NULL_MARK else f"N'{_esc(dept)}'"
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE {tbl} SET cDeptCode={val} WHERE Auto_ID={int(auto_id)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def bill_remain_sql(doc_id: int) -> str:
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(iRAmount_f,0))) + N'|' + "
        "CONVERT(varchar(20), CONVERT(decimal(18,2), ISNULL(iRAmount,0))) AS v "
        f"FROM Ap_Vouch WHERE Auto_ID={int(doc_id)};\n"
    )
