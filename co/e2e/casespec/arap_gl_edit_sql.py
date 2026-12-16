"""AR/AP 制单、重做、坏账与总账修改、冲销、结转的端到端 SQL 查询。"""

from __future__ import annotations

from co.e2e.casespec.gl_voucher_sql import GlKey


def arap_gl_pick_sql(year: int) -> str:
    """挑一张本年度未结账期间、未审核未签字未记账未作废、含 bvalueedit=0 受控往来行且未被冲销的 AR/AP 凭证。"""
    return f"""SET NOCOUNT ON;
WITH cand AS (
    SELECT g.iyear, g.iperiod, g.csign, g.ino_id, g.coutsysname, g.coutno_id
    FROM dbo.GL_accvouch AS g
    JOIN dbo.GL_mend AS m ON m.iyear = g.iyear AND m.iperiod = g.iperiod
    WHERE g.iyear = {int(year)} AND g.iperiod BETWEEN 1 AND 12
      AND ISNULL(m.bflag, 0) = 0
      AND g.coutsysname IN (N'AR', N'AP')
      AND ISNULL(g.coutno_id, N'') <> N''
      AND ISNULL(g.ibook, 0) = 0 AND ISNULL(g.iflag, 0) = 0
      AND ISNULL(g.ccheck, N'') = N'' AND ISNULL(g.ccashier, N'') = N''
      AND ISNULL(g.cblueoutno_id, N'') = N'' AND ISNULL(g.bFlagOut, 0) = 0
    GROUP BY g.iyear, g.iperiod, g.csign, g.ino_id, g.coutsysname, g.coutno_id
    HAVING COUNT(*) BETWEEN 2 AND 10
       AND SUM(CASE WHEN ISNULL(g.bvalueedit, 1) = 0 AND UPPER(ISNULL(g.ccodecontrol, N'')) IN (N'AR', N'AP') THEN 1 ELSE 0 END) >= 1
       AND MAX(ISNULL(g.cdefine1,N'')) = N'' AND MAX(ISNULL(g.cdefine2,N'')) = N''
       AND MAX(ISNULL(g.cdefine3,N'')) = N'' AND MAX(ISNULL(g.cdefine4,N'')) = N''
)
SELECT TOP (1)
    N'ROW:' + CONVERT(varchar(4), c.iperiod) + N'|' + c.csign + N'|' + CONVERT(varchar(12), c.ino_id)
    + N'|' + c.coutsysname + N'|' + c.coutno_id AS v
FROM cand AS c
ORDER BY c.iperiod DESC, c.ino_id DESC;
"""


def arap_gl_locked_line_sql(year: int, key: GlKey) -> str:
    """查 AR/AP 凭证第一个锁金额行（bvalueedit=0）的 inid（1-based）。"""
    sign = key.sign.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(12), g.inid) AS v
FROM dbo.GL_accvouch AS g
WHERE g.iyear = {int(year)} AND g.iperiod = {key.period} AND g.csign = N'{sign}' AND g.ino_id = {key.no}
  AND ISNULL(g.bvalueedit, 1) = 0
ORDER BY g.inid;
"""


def arap_gl_verify_sql(year: int, key: GlKey, out_sys: str, out_no: str) -> str:
    """核对 AR/AP 凭证修改后来源列、线索号、锁定标志及往来明细 ino_id 对齐（返回不合规行数，0 为通过）。"""
    sign = key.sign.replace("'", "''")
    sys_s = out_sys.replace("'", "''")
    no_s = out_no.replace("'", "''")
    detail = "dbo.Ap_Detail" if out_sys.upper() == "AP" else "dbo.Ar_Detail"
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(12),
    (SELECT COUNT(*) FROM dbo.GL_accvouch AS g
     WHERE g.iyear = {int(year)} AND g.iperiod = {key.period} AND g.csign = N'{sign}' AND g.ino_id = {key.no}
       AND (ISNULL(g.coutsysname, N'') <> N'{sys_s}'
         OR ISNULL(g.coutno_id, N'') <> N'{no_s}'
         OR ISNULL(g.coutid, N'') = N''
         OR g.doutbilldate IS NULL OR g.doutdate IS NULL
         OR ISNULL(g.cpzchcode, N'') = N''))
    + (SELECT COUNT(*) FROM {detail} AS d
       LEFT JOIN dbo.GL_accvouch AS g
         ON g.iyear = {int(year)} AND g.iperiod = {key.period} AND g.csign = N'{sign}' AND g.ino_id = {key.no} AND g.inid = d.ino_id
       WHERE d.cPZid = N'{no_s}' AND ISNULL(d.ino_id, 0) > 0
         AND (g.inid IS NULL OR UPPER(ISNULL(g.ccode, N'')) <> UPPER(ISNULL(d.cCode, N''))))
    + (SELECT CASE WHEN COUNT(*) = 0 THEN 1 ELSE 0 END FROM dbo.GL_accvouch AS g
       WHERE g.iyear = {int(year)} AND g.iperiod = {key.period} AND g.csign = N'{sign}' AND g.ino_id = {key.no}
         AND ISNULL(g.bvalueedit, 1) = 0 AND UPPER(ISNULL(g.ccodecontrol, N'')) IN (N'AR', N'AP'))
) AS v;
"""


def fx_sale_pick_sql(year: int) -> str:
    """挑一张本年度已应收审核、登记期间未结账且可在原日期还原的外币销售发票。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1)
    N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + h.cexch_name + N'|' + ISNULL(d.cPZid, N'')
    + N'|' + ISNULL(CONVERT(varchar(10), g.dbill_date, 23), N'')
    + N'|' + REPLACE(ISNULL(g.cdigest, N''), N'|', N' ') AS v
FROM dbo.SaleBillVouch AS h
JOIN dbo.Ar_Detail AS d ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
LEFT JOIN dbo.GL_accvouch AS g ON g.iyear = {int(year)} AND g.coutno_id = d.cPZid AND g.inid = 1
LEFT JOIN dbo.GL_mend AS gm ON gm.iyear = g.iyear AND gm.iperiod = g.iperiod
WHERE YEAR(h.dDate) = {int(year)}
  AND ISNULL(h.cVerifier, N'') <> N'' AND ISNULL(h.bReturnFlag, 0) = 0
  AND d.cFlag = N'AR' AND d.cProcStyle = d.cVouchType AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND ISNULL(h.cexch_name, N'') <> N''
  AND h.cexch_name <> (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
  AND ISNULL(h.iExchRate, 0) > 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cVouchType = h.cVouchType AND x.cVouchID = h.cSBVCode AND x.cProcStyle = N'XJ')
  AND (
      (ISNULL(d.cPZid, N'') = N'' AND NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS o WHERE o.coutbillsign = h.cVouchType AND o.coutid = h.cSBVCode AND ISNULL(o.coutsysname, N'GL') IN (N'AR', N'GL')))
      OR (ISNULL(d.cPZid, N'') LIKE N'AR%' AND g.inid = 1 AND ISNULL(g.ibook, 0) = 0 AND ISNULL(g.iflag, 0) = 0
          AND ISNULL(g.ccheck, N'') = N'' AND ISNULL(g.ccashier, N'') = N''
          AND ISNULL(gm.bflag, 1) = 0 AND ISNULL(gm.bflag_AR, 1) = 0
          AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS s WHERE s.cPZid = d.cPZid AND s.cVouchID <> h.cSBVCode)
          AND (NOT EXISTS (SELECT 1 FROM dbo.AccInformation WHERE cSysID = N'GL' AND cName = N'bMakShtSort' AND LOWER(LTRIM(RTRIM(cValue))) IN (N'1', N'true'))
               OR g.dbill_date >= (SELECT MAX(x.dbill_date) FROM dbo.GL_accvouch AS x WHERE x.iyear = g.iyear AND x.iperiod = g.iperiod AND x.csign = g.csign)))
  )
ORDER BY CASE WHEN ISNULL(d.cPZid, N'') = N'' THEN 0 ELSE 1 END, h.SBVID DESC;
"""


def red_sale_pick_sql(year: int) -> str:
    """挑一张本年度已应收审核、登记期间未结账且可在原日期还原的红字销售发票。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1)
    N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + ISNULL(d.cPZid, N'')
    + N'|' + ISNULL(CONVERT(varchar(10), g.dbill_date, 23), N'')
    + N'|' + REPLACE(ISNULL(g.cdigest, N''), N'|', N' ') AS v
FROM dbo.SaleBillVouch AS h
JOIN dbo.Ar_Detail AS d ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
LEFT JOIN dbo.GL_accvouch AS g ON g.iyear = {int(year)} AND g.coutno_id = d.cPZid AND g.inid = 1
LEFT JOIN dbo.GL_mend AS gm ON gm.iyear = g.iyear AND gm.iperiod = g.iperiod
WHERE YEAR(h.dDate) = {int(year)}
  AND ISNULL(h.cVerifier, N'') <> N'' AND ISNULL(h.bReturnFlag, 0) = 1
  AND d.cFlag = N'AR' AND d.cProcStyle = d.cVouchType AND d.iPeriod > 0
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cVouchType = h.cVouchType AND x.cVouchID = h.cSBVCode AND x.cProcStyle = N'XJ')
  AND (
      (ISNULL(d.cPZid, N'') = N'' AND NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS o WHERE o.coutbillsign = h.cVouchType AND o.coutid = h.cSBVCode AND ISNULL(o.coutsysname, N'GL') IN (N'AR', N'GL')))
      OR (ISNULL(d.cPZid, N'') LIKE N'AR%' AND g.inid = 1 AND ISNULL(g.ibook, 0) = 0 AND ISNULL(g.iflag, 0) = 0
          AND ISNULL(g.ccheck, N'') = N'' AND ISNULL(g.ccashier, N'') = N''
          AND ISNULL(gm.bflag, 1) = 0 AND ISNULL(gm.bflag_AR, 1) = 0
          AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS s WHERE s.cPZid = d.cPZid AND s.cVouchID <> h.cSBVCode)
          AND (NOT EXISTS (SELECT 1 FROM dbo.AccInformation WHERE cSysID = N'GL' AND cName = N'bMakShtSort' AND LOWER(LTRIM(RTRIM(cValue))) IN (N'1', N'true'))
               OR g.dbill_date >= (SELECT MAX(x.dbill_date) FROM dbo.GL_accvouch AS x WHERE x.iyear = g.iyear AND x.iperiod = g.iperiod AND x.csign = g.csign)))
  )
ORDER BY CASE WHEN ISNULL(d.cPZid, N'') = N'' THEN 0 ELSE 1 END, h.SBVID DESC;
"""


def red_sale_ref_sql() -> str:
    """挑一张账套里已由 U8 制单的本币红字销售发票作为克隆蓝本。"""
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + d.cPZid AS v
FROM dbo.SaleBillVouch AS h
JOIN dbo.Ar_Detail AS d ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode AND d.cProcStyle = d.cVouchType
WHERE ISNULL(h.bReturnFlag, 0) = 1 AND ISNULL(h.bFirst, 0) = 0
  AND ISNULL(h.cChecker, N'') <> N'' AND ISNULL(h.cInvalider, N'') = N''
  AND d.cFlag = N'AR' AND ISNULL(d.cPZid, N'') LIKE N'AR%'
  AND h.cexch_name = (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cPZid = d.cPZid AND x.cVouchID <> h.cSBVCode)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cVouchType = h.cVouchType AND x.cVouchID = h.cSBVCode AND x.cProcStyle = N'XJ')
ORDER BY h.SBVID DESC;
"""


def writeoff_9p_pick_sql(year: int) -> str:
    """挑一个本年度未制单、借贷平衡、期间未结账的应收 9P 核销批次。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + d.cCancelNo + N'|' + CONVERT(varchar(10), MAX(d.dRegDate), 23) AS v
FROM dbo.Ar_Detail AS d
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = d.iPeriod
WHERE d.cFlag = N'AR' AND d.cProcStyle = N'9P' AND d.cCancelNo LIKE N'HXAR%'
  AND YEAR(d.dRegDate) = {int(year)} AND d.iPeriod > 0
  AND ISNULL(d.cPZid, N'') = N'' AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Detail AS p WHERE p.cCancelNo = d.cCancelNo)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cCancelNo = d.cCancelNo AND (ISNULL(x.cPZid, N'') <> N'' OR (ISNULL(x.iFlag, 0) <> 6 AND ISNULL(x.cCode, N'') = N'')))
GROUP BY d.cCancelNo
HAVING SUM(ISNULL(d.iDAmount, 0)) = SUM(ISNULL(d.iCAmount, 0))
   AND SUM(ABS(ISNULL(d.iDAmount, 0)) + ABS(ISNULL(d.iCAmount, 0))) > 0
ORDER BY d.cCancelNo DESC;
"""


def ap_redo_pick_sql(year: int) -> str:
    """挑一张本年度未审核未记账未结账的采购发票 AP 凭证（单张或合并，原始行）。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + d.cPZid + N'|' + CONVERT(varchar(10), g.dbill_date, 23) AS v
FROM dbo.Ap_Detail AS d
JOIN dbo.GL_accvouch AS g ON g.iyear = {int(year)} AND g.coutno_id = d.cPZid AND g.inid = 1
JOIN dbo.GL_mend AS m ON m.iyear = {int(year)} AND m.iperiod = g.iperiod
WHERE d.cFlag = N'AP' AND d.cProcStyle = d.cVouchType AND d.cVouchType IN (N'01', N'02')
  AND ISNULL(d.cPZid, N'') LIKE N'AP%'
  AND ISNULL(g.ibook, 0) = 0 AND ISNULL(g.iflag, 0) = 0
  AND ISNULL(g.ccheck, N'') = N'' AND ISNULL(g.ccashier, N'') = N''
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AP, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS r WHERE r.cPZid = d.cPZid)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Detail AS x WHERE x.cPZid = d.cPZid AND (x.cProcStyle <> x.cVouchType OR x.cVouchType NOT IN (N'01', N'02')))
ORDER BY g.iperiod DESC, g.ino_id DESC;
"""


def fx_bad_debt_pick_sql(year: int) -> str:
    """挑一张未结账、有余额的外币应收单，供外币坏账发生 9G 与外币制单拒绝测试。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + h.cDwCode + N'|' + h.cexch_name + N'|' + h.cVouchType + N'|' + h.cVouchID AS v
FROM dbo.Ap_Vouch AS h
WHERE h.cFlag = N'AR' AND h.cVouchType LIKE N'R%' AND h.cVouchType <> N'RZ'
  AND ISNULL(h.cCheckMan, N'') <> N''
  AND ISNULL(h.cexch_name, N'') <> N''
  AND h.cexch_name <> (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
  AND ISNULL(h.iExchRate, 0) > 0
  AND ISNULL(h.iRAmount_f, 0) >= 10
  AND YEAR(h.dVouchDate) <= {int(year)}
ORDER BY h.Auto_ID DESC;
"""


def posted_gl_pick_sql(year: int) -> str:
    """挑一张本年度已记账、未作废、无自定义项、未被冲销、恰有 2 条同额借贷分录且额 >= 100 的总账凭证。"""
    return f"""SET NOCOUNT ON;
WITH rev AS (
    SELECT DISTINCT cblueoutno_id FROM dbo.GL_accvouch
    WHERE iyear = {int(year)} AND ISNULL(cblueoutno_id, N'') <> N'' AND ISNULL(iflag, 0) = 0
)
SELECT TOP (1)
    N'ROW:' + CONVERT(varchar(4), g.iperiod) + N'|' + g.csign + N'|' + CONVERT(varchar(12), g.ino_id)
    + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 2), MAX(g.md))) AS v
FROM dbo.GL_accvouch AS g
WHERE g.iyear = {int(year)} AND g.iperiod BETWEEN 1 AND 12
  AND ISNULL(g.ibook, 0) = 1 AND ISNULL(g.iflag, 0) = 0
  AND ISNULL(g.coutsysname, N'') = N'' AND ISNULL(g.cblueoutno_id, N'') = N''
  AND (ISNULL(g.coutno_id, N'') = N'' OR g.coutno_id NOT IN (SELECT cblueoutno_id FROM rev))
GROUP BY g.iperiod, g.csign, g.ino_id
HAVING COUNT(*) = 2
   AND SUM(ISNULL(g.md, 0)) = SUM(ISNULL(g.mc, 0)) AND MAX(g.md) >= 100
   AND MAX(ISNULL(g.cexch_name, N'')) = N'' AND MAX(ABS(ISNULL(g.nd_s, 0))) = 0 AND MAX(ABS(ISNULL(g.nc_s, 0))) = 0
   AND MAX(ISNULL(g.cdefine1, N'')) = N'' AND MAX(ISNULL(g.cdefine2, N'')) = N'' AND MAX(ISNULL(g.cdefine3, N'')) = N''
ORDER BY g.iperiod DESC, g.ino_id DESC;
"""


def open_gl_period_sql(year: int) -> str:
    """本年度最大的总账未结账期间。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(4), iperiod) AS v
FROM dbo.GL_mend
WHERE iyear = {int(year)} AND iperiod BETWEEN 1 AND 12 AND ISNULL(bflag, 0) = 0
ORDER BY iperiod DESC;
"""


def fx_repeat_period_sql(year: int) -> str:
    """挑一个本年度总账未结账且本期已有未作废汇兑损益凭证的期间。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(4), g.iperiod) AS v
FROM dbo.GL_accvouch AS g
JOIN dbo.GL_mend AS m ON m.iyear = g.iyear AND m.iperiod = g.iperiod
WHERE g.iyear = {int(year)} AND g.iperiod BETWEEN 1 AND 12
  AND ISNULL(m.bflag, 0) = 0 AND ISNULL(g.iflag, 0) = 0
  AND g.coutsign = N'汇兑损益'
GROUP BY g.iperiod
ORDER BY g.iperiod DESC;
"""
