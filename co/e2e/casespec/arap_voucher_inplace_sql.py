"""应收凭证原地改正用例（arap_voucher_inplace）的回读与通道内造数 SQL。

标识符是常量；外部业务号经 safe_pz 校验。每条 SQL 输出 ROW:<值> 并通过 sqlguard。
"""

from __future__ import annotations

from co.e2e.casespec.arap_voucher_merge_sql import safe_pz

_GL_COLS = (
    "iperiod, csign, isignseq, ino_id, inid, dbill_date, idoc, cbill, ibook, cdigest, ccode,"
    " md, mc, md_f, mc_f, nfrat, nd_s, nc_s,"
    " cdept_id, cperson_id, ccus_id, csup_id, citem_id, citem_class, cname, ccode_equal,"
    " coutaccset, ioutyear, coutsysname, doutbilldate, ioutperiod, coutsign, coutno_id, doutdate, coutbillsign, coutid,"
    " bvouchedit, bvouchAddordele, bvouchmoneyhold, bvalueedit, bcodeedit, ccodecontrol, bPCSedit, bDeptedit, bItemedit, bCusSupInput,"
    " iyear, iYPeriod, tvouchtime, cpzchcode"
)
_GL_COPY = (
    "iperiod, csign, isignseq, ino_id, 2, dbill_date, idoc, cbill, ibook, cdigest, ccode,"
    " @m2, 0, 0, 0, nfrat, 0, 0,"
    " cdept_id, cperson_id, ccus_id, csup_id, citem_id, citem_class, cname, ccode_equal,"
    " coutaccset, ioutyear, coutsysname, doutbilldate, ioutperiod, coutsign, coutno_id, doutdate, coutbillsign, coutid,"
    " bvouchedit, bvouchAddordele, bvouchmoneyhold, bvalueedit, bcodeedit, ccodecontrol, bPCSedit, bDeptedit, bItemedit, bCusSupInput,"
    " iyear, iYPeriod, tvouchtime, cpzchcode"
)


def _one(expr: str, frm: str = "") -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v" + ("\n" + frm if frm else "") + ";\n"


def maker_date_sql(pz: str) -> str:
    """凭证制单人|制单日期|行数（按外部业务号）；找不到为空。用于核对 rebuild 后制单人、日期不变且行数恢复默认形态。"""
    safe = safe_pz(pz)
    expr = (
        "ISNULL(MAX(ISNULL(g.cbill, N'')) + N'|' + CONVERT(varchar(10), MIN(g.dbill_date), 23)"
        " + N'|' + CONVERT(varchar(12), COUNT(*)), N'')"
    )
    return _one(expr, f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}'")


def manual_no_sql() -> str:
    """总账选项 bProofSndSprt（手工编号）：1 为开，0 为关。"""
    expr = (
        "ISNULL((SELECT TOP (1) CASE WHEN LOWER(LTRIM(RTRIM(ISNULL(cValue, N'')))) IN (N'1', N'true')"
        " THEN N'1' ELSE N'0' END FROM dbo.AccInformation WHERE cSysID = N'GL' AND cName = N'bProofSndSprt'), N'0')"
    )
    return _one(expr)


def sort_order_sql() -> str:
    """总账选项 bMakShtSort（制单序时控制）：1 为开（缺省开），0 为关。"""
    expr = (
        "ISNULL((SELECT TOP (1) CASE WHEN LOWER(LTRIM(RTRIM(ISNULL(cValue, N'')))) IN (N'1', N'true')"
        " THEN N'1' ELSE N'0' END FROM dbo.AccInformation WHERE cSysID = N'GL' AND cName = N'bMakShtSort'), N'1')"
    )
    return _one(expr)


def detail_remark_sql(pz: str) -> str:
    """往来明细原始行数|ino_id=1 行数|isignseq=凭证期间行数|GL_CodeRemark 行数。"""
    safe = safe_pz(pz)
    key = (
        f"(SELECT TOP (1) iyear AS y, iperiod AS p, csign AS s, ino_id AS n"
        f" FROM dbo.GL_accvouch WHERE coutno_id = N'{safe}')"
    )
    expr = (
        f"CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ar_Detail WHERE cPZid = N'{safe}' AND cProcStyle = cVouchType))"
        f" + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ar_Detail"
        f" WHERE cPZid = N'{safe}' AND cProcStyle = cVouchType AND ino_id = 1))"
        f" + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ar_Detail AS d CROSS JOIN {key} AS k"
        f" WHERE d.cPZid = N'{safe}' AND d.cProcStyle = d.cVouchType AND d.isignseq = k.p))"
        f" + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.GL_CodeRemark AS r INNER JOIN {key} AS k"
        " ON r.iyear = k.y AND r.iPeriod = k.p AND r.csign = k.s AND r.iNo_id = k.n))"
    )
    return _one(expr)


def reshape_old_0590_sql(pz: str) -> str:
    """通道内造数：把两行发票的合并凭证拆成旧形态（2 条往来行、清 ccodecontrol/GL_CodeRemark、Ar_Detail ino_id=1,2 且 isignseq=NULL）。"""
    safe = safe_pz(pz)
    return (
        "SET NOCOUNT ON;\n"
        f"DECLARE @pz nvarchar(30) = N'{safe}';\n"
        "DECLARE @a1 int, @a2 int, @m1 money, @m2 money;\n"
        "SELECT @a1 = MAX(CASE WHEN rn = 1 THEN Auto_ID END),\n"
        "       @a2 = MAX(CASE WHEN rn = 2 THEN Auto_ID END),\n"
        "       @m1 = MAX(CASE WHEN rn = 1 THEN iDAmount END),\n"
        "       @m2 = MAX(CASE WHEN rn = 2 THEN iDAmount END)\n"
        "FROM (SELECT Auto_ID, iDAmount, ROW_NUMBER() OVER (ORDER BY Auto_ID) AS rn\n"
        "      FROM dbo.Ar_Detail WHERE cPZid = @pz AND cProcStyle = cVouchType) AS d;\n"
        "IF @a1 IS NULL OR @a2 IS NULL OR @m1 IS NULL OR @m2 IS NULL\n"
        "   OR (SELECT COUNT(*) FROM dbo.Ar_Detail WHERE cPZid = @pz AND cProcStyle = cVouchType) <> 2\n"
        "   OR (SELECT COUNT(*) FROM dbo.GL_accvouch WHERE coutno_id = @pz AND inid = 1 AND md = @m1 + @m2) <> 1\n"
        "BEGIN\n"
        "    SELECT N'ROW:BAD' AS v;\n"
        "    RETURN;\n"
        "END;\n"
        "BEGIN TRAN;\n"
        "UPDATE dbo.GL_accvouch SET inid = inid + 1 WHERE coutno_id = @pz AND inid >= 2;\n"
        f"INSERT INTO dbo.GL_accvouch ({_GL_COLS})\n"
        f"SELECT {_GL_COPY}\n"
        "FROM dbo.GL_accvouch WHERE coutno_id = @pz AND inid = 1;\n"
        "UPDATE dbo.GL_accvouch SET md = @m1 WHERE coutno_id = @pz AND inid = 1;\n"
        "UPDATE dbo.GL_accvouch\n"
        "SET ccodecontrol = NULL, bPCSedit = 1, bCusSupInput = 1, bvouchmoneyhold = 1,\n"
        "    ctext1 = N'', ctext2 = N'', doutdate = NULL\n"
        "WHERE coutno_id = @pz;\n"
        "DELETE r FROM dbo.GL_CodeRemark AS r\n"
        "INNER JOIN (SELECT TOP (1) iyear, iperiod, csign, ino_id FROM dbo.GL_accvouch WHERE coutno_id = @pz) AS k\n"
        "ON r.iyear = k.iyear AND r.iPeriod = k.iperiod AND r.csign = k.csign AND r.iNo_id = k.ino_id;\n"
        "UPDATE dbo.Ar_Detail\n"
        "SET ino_id = CASE WHEN Auto_ID = @a1 THEN 1 ELSE 2 END, isignseq = NULL\n"
        "WHERE cPZid = @pz AND cProcStyle = cVouchType;\n"
        "COMMIT TRAN;\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), COUNT(*)) AS v FROM dbo.GL_accvouch WHERE coutno_id = @pz;\n"
    )


def voucher_inplace_samples() -> list[tuple[str, str]]:
    pz = "AR0000000000001"
    return [
        ("avi-maker-date", maker_date_sql(pz)),
        ("avi-manual-no", manual_no_sql()),
        ("avi-sort-order", sort_order_sql()),
        ("avi-detail-remark", detail_remark_sql(pz)),
        ("avi-reshape-0590", reshape_old_0590_sql(pz)),
    ]
