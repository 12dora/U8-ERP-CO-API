"""U8 制单引擎（ArapZdEngine）端到端用例的 SQL 查询与环境状态读写。"""

from __future__ import annotations


def acc_opt_get_sql(sys_id: str, name: str) -> str:
    """读取 AccInformation 选项当前 cValue。"""
    s = sys_id.replace("'", "''")
    n = name.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + ISNULL(LTRIM(RTRIM(cValue)), N'') AS v
FROM dbo.AccInformation WHERE cSysID = N'{s}' AND cName = N'{n}';
"""


def acc_opt_set_sql(sys_id: str, name: str, value: str) -> str:
    """修改 AccInformation 选项值并返回生效值。"""
    s = sys_id.replace("'", "''")
    n = name.replace("'", "''")
    v = value.replace("'", "''")
    return f"""SET NOCOUNT ON;
UPDATE dbo.AccInformation SET cValue = N'{v}' WHERE cSysID = N'{s}' AND cName = N'{n}';
SELECT TOP (1) N'ROW:' + ISNULL(LTRIM(RTRIM(cValue)), N'') AS v
FROM dbo.AccInformation WHERE cSysID = N'{s}' AND cName = N'{n}';
"""


def gl_rows_sql(pz_id: str) -> str:
    """回读总账凭证关键列（用于比对与断言）。"""
    pz = pz_id.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(6), inid) + N'|' + ccode + N'|'
    + CONVERT(varchar(30), CONVERT(decimal(28, 2), ISNULL(md, 0))) + N'|'
    + CONVERT(varchar(30), CONVERT(decimal(28, 2), ISNULL(mc, 0))) + N'|'
    + ISNULL(cexch_name, N'') + N'|' + ISNULL(csettle, N'') + N'|'
    + ISNULL(coutsign, N'') + N'|' + ISNULL(coutbillsign, N'') + N'|'
    + ISNULL(coutid, N'') + N'|' + CONVERT(varchar(6), ISNULL(idoc, 0)) + N'|'
    + ISNULL(ccodecontrol, N'') + N'|' + CONVERT(varchar(4), ISNULL(bvalueedit, 0)) AS v
FROM dbo.GL_accvouch WHERE coutno_id = N'{pz}' ORDER BY inid;
"""


def detail_pz_count_sql(pz_id: str, style: str) -> str:
    """统计 Ar_Detail 中带指定 cPZid 与 cProcStyle 的行数。"""
    pz = pz_id.replace("'", "''")
    st = style.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(12), COUNT(*)) AS v
FROM dbo.Ar_Detail WHERE cPZid = N'{pz}' AND cProcStyle = N'{st}';
"""


def pick_unvouchered_pair_sql(kind: str, year: int) -> str:
    """挑选两张本年度已审核、未制单、期间未结账的同类型单据 id（ar_receipt / sale_invoice / ar_bill）。"""
    if kind == "ar_receipt":
        return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + CONVERT(varchar(20), h.iID) + N'|' + h.cVouchID + N'|' + CONVERT(varchar(10), h.dVouchDate, 23) AS v
FROM dbo.Ap_CloseBill AS h
JOIN dbo.Ar_Detail AS d ON d.cFlag = N'AR' AND d.cVouchType = N'48' AND d.cVouchID = h.cVouchID AND d.cProcStyle = N'48'
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE h.cFlag = N'AR' AND h.cVouchType = N'48' AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cPzID, N'') = N'' AND ISNULL(d.cPZid, N'') = N''
  AND YEAR(h.dVouchDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cFlag = N'AR' AND x.cVouchType = N'48' AND x.cVouchID = h.cVouchID AND (ISNULL(x.cPZid, N'') <> N'' OR x.cProcStyle = N'9H'))
GROUP BY h.iID, h.cVouchID, h.dVouchDate
ORDER BY h.iID DESC;
"""
    if kind == "sale_invoice":
        return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + h.cSBVCode + N'|' + CONVERT(varchar(10), h.dDate, 23) AS v
FROM dbo.SaleBillVouch AS h
JOIN dbo.Ar_Detail AS d ON d.cFlag = N'AR' AND d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode AND d.cProcStyle = h.cVouchType
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE ISNULL(h.cVerifier, N'') <> N'' AND ISNULL(h.bReturnFlag, 0) = 0
  AND ISNULL(d.cPZid, N'') = N'' AND YEAR(h.dDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cFlag = N'AR' AND x.cVouchType = h.cVouchType AND x.cVouchID = h.cSBVCode AND (ISNULL(x.cPZid, N'') <> N'' OR x.cProcStyle = N'XJ'))
GROUP BY h.SBVID, h.cSBVCode, h.dDate
ORDER BY h.SBVID DESC;
"""
    return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + CONVERT(varchar(20), h.Auto_ID) + N'|' + h.cVouchID + N'|' + CONVERT(varchar(10), h.dVouchDate, 23) AS v
FROM dbo.Ap_Vouch AS h
JOIN dbo.Ar_Detail AS d ON d.cFlag = N'AR' AND d.cVouchType = N'R0' AND d.cVouchID = h.cVouchID AND d.cProcStyle = N'R0'
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE h.cFlag = N'AR' AND h.cVouchType = N'R0' AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cPZid, N'') = N'' AND ISNULL(d.cPZid, N'') = N''
  AND YEAR(h.dVouchDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cFlag = N'AR' AND x.cVouchType = N'R0' AND x.cVouchID = h.cVouchID AND ISNULL(x.cPZid, N'') <> N'')
GROUP BY h.Auto_ID, h.cVouchID, h.dVouchDate
ORDER BY h.Auto_ID DESC;
"""


def pick_unvouchered_ap_pair_sql(kind: str, year: int) -> str:
    """挑选最多两张本年度已审核、未制单、期间未结账的应付侧单据（ap_payment / purchase_invoice / ap_bill）。"""
    if kind == "ap_payment":
        return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + CONVERT(varchar(20), h.iID) + N'|' + h.cVouchID + N'|' + CONVERT(varchar(10), h.dVouchDate, 23) AS v
FROM dbo.Ap_CloseBill AS h
JOIN dbo.Ap_Detail AS d ON d.cFlag = N'AP' AND d.cVouchType = N'49' AND d.cVouchID = h.cVouchID AND d.cProcStyle = N'49'
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE h.cFlag = N'AP' AND h.cVouchType = N'49' AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cPzID, N'') = N'' AND ISNULL(d.cPZid, N'') = N''
  AND YEAR(h.dVouchDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AP, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Detail AS x WHERE x.cFlag = N'AP' AND x.cVouchType = N'49' AND x.cVouchID = h.cVouchID AND ISNULL(x.cPZid, N'') <> N'')
GROUP BY h.iID, h.cVouchID, h.dVouchDate
ORDER BY h.iID DESC;
"""
    if kind == "purchase_invoice":
        return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + CONVERT(varchar(20), h.PBVID) + N'|' + h.cPBVCode + N'|' + CONVERT(varchar(10), h.dPBVDate, 23) AS v
FROM dbo.PurBillVouch AS h
JOIN dbo.Ap_Detail AS d ON d.cFlag = N'AP' AND d.cVouchType = h.cPBVBillType AND d.cVouchID = h.cPBVCode AND d.cProcStyle = h.cPBVBillType
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE ISNULL(h.cPBVVerifier, N'') <> N'' AND ISNULL(h.bNegative, 0) = 0
  AND ISNULL(d.cPZid, N'') = N'' AND YEAR(h.dPBVDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AP, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Detail AS x WHERE x.cFlag = N'AP' AND x.cVouchType = h.cPBVBillType AND x.cVouchID = h.cPBVCode AND (ISNULL(x.cPZid, N'') <> N'' OR x.cProcStyle = N'XJ'))
GROUP BY h.PBVID, h.cPBVCode, h.dPBVDate
ORDER BY h.PBVID DESC;
"""
    return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + CONVERT(varchar(20), h.Auto_ID) + N'|' + h.cVouchID + N'|' + CONVERT(varchar(10), h.dVouchDate, 23) AS v
FROM dbo.Ap_Vouch AS h
JOIN dbo.Ap_Detail AS d ON d.cFlag = N'AP' AND d.cVouchType = N'P0' AND d.cVouchID = h.cVouchID AND d.cProcStyle = N'P0'
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE h.cFlag = N'AP' AND h.cVouchType = N'P0' AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cPZid, N'') = N'' AND ISNULL(d.cPZid, N'') = N''
  AND YEAR(h.dVouchDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AP, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Detail AS x WHERE x.cFlag = N'AP' AND x.cVouchType = N'P0' AND x.cVouchID = h.cVouchID AND ISNULL(x.cPZid, N'') <> N'')
GROUP BY h.Auto_ID, h.cVouchID, h.dVouchDate
ORDER BY h.Auto_ID DESC;
"""


def pick_payment_template_sql(year: int) -> str:
    """挑选账套里一条本币银行结算付款单的模板要素（供应商、结算方式、结算科目、应付科目、部门）。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1)
    N'ROW:' + h.cDwCode + N'|' + h.cSSCode + N'|' + h.cCode + N'|' + b.cKm + N'|' + ISNULL(h.cDeptCode, N'') AS v
FROM dbo.Ap_CloseBill AS h
JOIN dbo.Ap_CloseBills AS b ON b.iID = h.iID AND b.iType = 0
JOIN dbo.code AS c ON c.iyear = {int(year)} AND c.ccode = h.cCode AND (ISNULL(c.bbank, 0) = 1 OR ISNULL(c.bcash, 0) = 1)
WHERE h.cFlag = N'AP' AND h.cVouchType = N'49' AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cSSCode, N'') <> N'' AND ISNULL(b.cKm, N'') <> N''
  AND h.cexch_name = (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
ORDER BY h.iID DESC;
"""


def pick_receipt_template_sql(year: int) -> str:
    """挑选账套里一条本币银行结算收款单的模板要素（客户、结算方式、结算科目、应收科目、部门）。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1)
    N'ROW:' + h.cDwCode + N'|' + h.cSSCode + N'|' + h.cCode + N'|' + b.cKm + N'|' + ISNULL(h.cDeptCode, N'') AS v
FROM dbo.Ap_CloseBill AS h
JOIN dbo.Ap_CloseBills AS b ON b.iID = h.iID AND b.iType = 0
JOIN dbo.code AS c ON c.iyear = {int(year)} AND c.ccode = h.cCode AND (ISNULL(c.bbank, 0) = 1 OR ISNULL(c.bcash, 0) = 1)
WHERE h.cFlag = N'AR' AND h.cVouchType = N'48' AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cSSCode, N'') <> N'' AND ISNULL(b.cKm, N'') <> N''
  AND h.cexch_name = (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
ORDER BY h.iID DESC;
"""


def pick_cash_item_sql() -> str:
    """挑一个未关闭的现金流量项目编码（fitemss98.citemcode），供现结 XJ 制单传 cash_items。"""
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + citemcode AS v
FROM dbo.fitemss98 WHERE ISNULL(bclose, 0) = 0 ORDER BY citemcode;
"""


def pick_invoice_opp_accounts_sql(year: int, flag: str) -> str:
    """读取本年度销售收入与销项税默认科目（以及账套所有收入/税金对方科目，供现金流量项兜底）。"""
    f = "R" if flag == "AR" else "P"
    return f"""SET NOCOUNT ON;
SELECT DISTINCT N'ROW:' + v AS v FROM (
    SELECT cArCode AS v FROM dbo.Ap_InputCode WHERE iYear = {int(year)} AND cFlag = N'{f}' AND cNote_f IN (N'xssrkm', N'xssjkm') AND ISNULL(cArCode, N'') <> N''
    UNION
    SELECT cSaIncomeCode FROM dbo.AP_OppCodeSet WHERE iyear = {int(year)} AND cFlag = N'AR' AND ISNULL(cSaIncomeCode, N'') <> N''
    UNION
    SELECT cYjzzsCode FROM dbo.AP_OppCodeSet WHERE iyear = {int(year)} AND cFlag = N'AR' AND ISNULL(cYjzzsCode, N'') <> N''
) AS t;
"""


def pick_xj_invoice_sql(year: int) -> str:
    """挑选一张本年度单行蓝字已应收审核的本币销售发票（未制单优先，否则取可取消还原的未审核未记账单张凭证）。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1)
    N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + h.cSBVCode + N'|' + h.cCusCode
    + N'|' + CONVERT(varchar(10), h.dDate, 23) + N'|' + CONVERT(varchar(30), CONVERT(decimal(28, 2), SUM(b.iNatSum)))
    + N'|' + CONVERT(varchar(4), d.iPeriod) + N'|' + ISNULL(MAX(d.cPZid), N'')
    + N'|' + ISNULL(CONVERT(varchar(10), MAX(g.dbill_date), 23), N'') AS v
FROM dbo.SaleBillVouch AS h
JOIN dbo.SaleBillVouchs AS b ON b.SBVID = h.SBVID
JOIN dbo.Ar_Detail AS d ON d.cFlag = N'AR' AND d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode AND d.cProcStyle = h.cVouchType
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
LEFT JOIN dbo.GL_accvouch AS g ON g.iyear = {int(year)} AND g.coutno_id = d.cPZid AND g.inid = 1
LEFT JOIN dbo.GL_mend AS gm ON gm.iyear = g.iyear AND gm.iperiod = g.iperiod
WHERE h.cVouchType = N'26' AND ISNULL(h.cVerifier, N'') <> N'' AND ISNULL(h.bReturnFlag, 0) = 0
  AND YEAR(h.dDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND h.cexch_name = (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cFlag = N'AR' AND x.cVouchID = h.cSBVCode AND x.cProcStyle = N'XJ')
  AND (
      (ISNULL(d.cPZid, N'') = N'' AND NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS o WHERE o.coutbillsign = N'26' AND o.coutid = h.cSBVCode AND ISNULL(o.coutsysname, N'GL') IN (N'AR', N'GL')))
      OR (ISNULL(d.cPZid, N'') LIKE N'AR%' AND g.inid = 1 AND ISNULL(g.ibook, 0) = 0 AND ISNULL(g.iflag, 0) = 0
          AND ISNULL(g.ccheck, N'') = N'' AND ISNULL(g.ccashier, N'') = N''
          AND ISNULL(gm.bflag, 1) = 0 AND ISNULL(gm.bflag_AR, 1) = 0
          AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS s WHERE s.cPZid = d.cPZid AND s.cVouchID <> h.cSBVCode)
          AND (NOT EXISTS (SELECT 1 FROM dbo.AccInformation WHERE cSysID = N'GL' AND cName = N'bMakShtSort' AND LOWER(LTRIM(RTRIM(cValue))) IN (N'1', N'true'))
               OR g.dbill_date >= (SELECT MAX(x.dbill_date) FROM dbo.GL_accvouch AS x WHERE x.iyear = g.iyear AND x.iperiod = g.iperiod AND x.csign = g.csign)))
  )
GROUP BY h.SBVID, h.cSBVCode, h.cCusCode, h.dDate, d.iPeriod
HAVING COUNT(DISTINCT b.AutoID) = 1 AND SUM(b.iNatSum) > 0
ORDER BY CASE WHEN ISNULL(MAX(d.cPZid), N'') = N'' THEN 0 ELSE 1 END, h.SBVID DESC;
"""


def setup_xj_row_sql(inv: tuple[str, str, str, str, int], rec: tuple[str, str, str]) -> str:
    """在 Ar_Detail 中为测试发票插入现结 XJ 批次（发票侧 iFlag=6 匹配原口径 + 现结收款侧 iFlag=5 供 AP_ZD 生成分录）。"""
    inv_code, cus, amount, day, period = inv
    rec_code, sscode, bank = rec
    cno = "XJE2E_" + inv_code
    return f"""SET NOCOUNT ON;
INSERT INTO dbo.Ar_Detail
    (iPeriod, cVouchType, cVouchID, dVouchDate, dRegDate, cDwCode, cCode, iDAmount, iCAmount, iDAmount_f, iCAmount_f,
     cFlag, cDigest, cProcStyle, cCancelNo, iFlag, cCoVouchType, cCoVouchID, cSSCode, cexch_name, iExchRate, bPrePay, iBVid)
VALUES
    ({int(period)}, N'26', N'{inv_code}', CAST(CONVERT(date, N'{day}', 23) AS datetime),
     CAST(CONVERT(date, N'{day}', 23) AS datetime), N'{cus}', N'{bank}', 0, 0, 0, 0,
     N'AR', N'现结', N'XJ', N'{cno}', 6, N'26', N'{inv_code}', N'{sscode}', N'人民币', 1, 0, 0),
    ({int(period)}, N'48', N'{rec_code}', CAST(CONVERT(date, N'{day}', 23) AS datetime),
     CAST(CONVERT(date, N'{day}', 23) AS datetime), N'{cus}', N'{bank}', 0, {amount}, 0, {amount},
     N'AR', N'现结', N'XJ', N'{cno}', 5, N'26', N'{inv_code}', N'{sscode}', N'人民币', 1, 0, 0);
SELECT N'ROW:' + N'{cno}' AS v;
"""


def ensure_sstyle_sql(year: int, sscode: str, bank: str) -> str:
    """若结算方式科目设置（Ap_SStyleCode）缺该本币 AR 映射，临时补一行并返回新 Auto_ID（已有返回 0）。"""
    ss = sscode.replace("'", "''")
    bk = bank.replace("'", "''")
    return f"""SET NOCOUNT ON;
DECLARE @id int = 0;
IF NOT EXISTS (SELECT 1 FROM dbo.Ap_SStyleCode WHERE iyear = {int(year)} AND cFlag = N'AR' AND cSettleStyle = N'{ss}' AND cexch_name = N'人民币')
BEGIN
    INSERT INTO dbo.Ap_SStyleCode (cSettleStyle, cexch_name, cCode, cFlag, iyear)
    VALUES (N'{ss}', N'人民币', N'{bk}', N'AR', {int(year)});
    SET @id = ISNULL(CONVERT(int, SCOPE_IDENTITY()), 0);
END
SELECT N'ROW:' + CONVERT(varchar(12), @id) AS v;
"""


def delete_sstyle_sql(autoid: int) -> str:
    """删除临时补建的 Ap_SStyleCode 行。"""
    return f"""SET NOCOUNT ON;
DELETE FROM dbo.Ap_SStyleCode WHERE Auto_ID = {int(autoid)};
SELECT N'ROW:1' AS v;
"""


def cleanup_xj_row_sql(cno: str) -> str:
    """删除测试构造的现结 XJ 行。"""
    c = cno.replace("'", "''")
    return f"""SET NOCOUNT ON;
DELETE FROM dbo.Ar_Detail WHERE cProcStyle = N'XJ' AND cCancelNo = N'{c}';
SELECT N'ROW:1' AS v;
"""


def xj_backlink_state_sql(sbvid: int, rec_id: int, cno: str, pz_id: str) -> str:
    """核对现结制单回写三处（Ar_Detail XJ 行 / SaleBillVouchs.cClue / Ap_CloseBill.cPzID）是否全等于 pz_id。"""
    c = cno.replace("'", "''")
    pz = pz_id.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT N'ROW:'
    + CONVERT(varchar(6), (SELECT COUNT(*) FROM dbo.Ar_Detail WHERE cProcStyle = N'XJ' AND cCancelNo = N'{c}' AND ISNULL(cPZid, N'') = N'{pz}'))
    + N'|' + CONVERT(varchar(6), (SELECT COUNT(*) FROM dbo.SaleBillVouchs WHERE SBVID = {int(sbvid)} AND ISNULL(cClue, N'') = N'{pz}'))
    + N'|' + CONVERT(varchar(6), (SELECT COUNT(*) FROM dbo.Ap_CloseBill WHERE iID = {int(rec_id)} AND ISNULL(cPzID, N'') = N'{pz}')) AS v;
"""


def bad_jt4_snapshot_sql(year: int) -> str:
    """读取直接转销法相关设置快照（iBadAccDeal、Ar_BadPara.iJtStyle / cDyCode、hzrzkm 科目）。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:'
    + ISNULL((SELECT TOP 1 LTRIM(RTRIM(cValue)) FROM dbo.AccInformation WHERE cSysID = N'AR' AND cName = N'iBadAccDeal'), N'')
    + N'|' + ISNULL((SELECT TOP 1 CONVERT(varchar(6), ISNULL(iJtStyle, 0)) FROM dbo.Ar_BadPara WHERE iYear = {int(year)} ORDER BY autoid DESC), N'')
    + N'|' + ISNULL((SELECT TOP 1 ISNULL(cDyCode, N'') FROM dbo.Ar_BadPara WHERE iYear = {int(year)} ORDER BY autoid DESC), N'')
    + N'|' + ISNULL((SELECT TOP 1 ISNULL(cArCode, N'') FROM dbo.Ap_InputCode WHERE iYear = {int(year)} AND cFlag = N'R' AND cNote_f = N'hzrzkm' AND cArCodeName = N'人民币'), N'') AS v;
"""


def bad_jt4_apply_sql(year: int, bad_deal: str, jt_style: str, hzrzkm: str) -> str:
    """切换或还原直接转销法设置（iBadAccDeal、Ar_BadPara.iJtStyle、Ap_InputCode hzrzkm）。"""
    bd = bad_deal.replace("'", "''")
    js = jt_style.replace("'", "''")
    km = hzrzkm.replace("'", "''")
    return f"""SET NOCOUNT ON;
UPDATE dbo.AccInformation SET cValue = N'{bd}' WHERE cSysID = N'AR' AND cName = N'iBadAccDeal';
IF N'{js}' <> N''
    UPDATE dbo.Ar_BadPara SET iJtStyle = {int(js)} WHERE iYear = {int(year)};
IF N'{km}' = N''
    DELETE FROM dbo.Ap_InputCode WHERE iYear = {int(year)} AND cFlag = N'R' AND cNote_f = N'hzrzkm' AND cArCodeName = N'人民币';
ELSE IF EXISTS (SELECT 1 FROM dbo.Ap_InputCode WHERE iYear = {int(year)} AND cFlag = N'R' AND cNote_f = N'hzrzkm' AND cArCodeName = N'人民币')
    UPDATE dbo.Ap_InputCode SET cArCode = N'{km}' WHERE iYear = {int(year)} AND cFlag = N'R' AND cNote_f = N'hzrzkm' AND cArCodeName = N'人民币';
ELSE
    INSERT INTO dbo.Ap_InputCode (cNum, cNote, iyear, cFlag, cNote_f, cArCodeName, cArCode) VALUES (N'99', N'', {int(year)}, N'R', N'hzrzkm', N'人民币', N'{km}');
SELECT N'ROW:1' AS v;
"""


def pick_cny_bill_for_jt4_sql(year: int) -> str:
    """挑一张本位币已审核应收单或销售发票的往来明细用于直接转销法 9G 制单测试。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + d.cDwCode + N'|' + d.cVouchType + N'|' + d.cVouchID + N'|' + d.cCode + N'|' + CONVERT(varchar(4), d.iPeriod) AS v
FROM dbo.Ar_Detail AS d
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE d.cFlag = N'AR' AND d.cProcStyle IN (N'R0', N'26', N'27') AND d.cProcStyle = d.cVouchType
  AND d.cexch_name = (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
  AND ISNULL(d.iDAmount, 0) >= 20 AND YEAR(d.dVouchDate) <= {int(year)}
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
ORDER BY d.Auto_ID DESC;
"""


def insert_jt4_9g_sql(cno: str, bill: tuple[str, str, str, str, int], day: str) -> str:
    """插入一条直接转销法测试 9G 往来明细（清理时精确删除）。"""
    cus, vtype, vid, code, period = bill
    return f"""SET NOCOUNT ON;
INSERT INTO dbo.Ar_Detail
    (iPeriod, cVouchType, cVouchID, dVouchDate, dRegDate, cDwCode, cCode, iDAmount, iCAmount, iDAmount_f, iCAmount_f,
     cFlag, cDigest, cProcStyle, cCancelNo, iFlag, cCoVouchType, cCoVouchID, cexch_name, iExchRate, bPrePay, iBVid)
VALUES
    ({int(period)}, N'{vtype}', N'{vid}', CAST(CONVERT(date, N'{day}', 23) AS datetime),
     CAST(CONVERT(date, N'{day}', 23) AS datetime), N'{cus}', N'{code}', 0, 20.00, 0, 20.00,
     N'AR', N'直接转销9G测试', N'9G', N'{cno}', 0, N'{vtype}', N'{vid}', N'人民币', 1, 0, 0);
SELECT N'ROW:1' AS v;
"""


def delete_proc_rows_sql(cno: str) -> str:
    """精确删除测试插入的处理明细行。"""
    c = cno.replace("'", "''")
    return f"""SET NOCOUNT ON;
DELETE FROM dbo.Ar_Detail WHERE cCancelNo = N'{c}';
SELECT N'ROW:1' AS v;
"""

def latest_voucher_day_sql(day: str) -> str:
    """day 所在月份里已有凭证的最晚制单日期（yyyy-MM-dd，无凭证时为空），用于满足制单序时控制。"""
    d = day.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + ISNULL(CONVERT(nvarchar(10), MAX(g.dbill_date), 120), N'') AS v
FROM dbo.GL_accvouch g
WHERE g.dbill_date >= DATEADD(day, 1 - DAY(CONVERT(date, N'{d}')), CONVERT(date, N'{d}'))
  AND g.dbill_date < DATEADD(month, 1, DATEADD(day, 1 - DAY(CONVERT(date, N'{d}')), CONVERT(date, N'{d}')))
  AND ISNULL(g.iflag, 0) <> 1;
"""
