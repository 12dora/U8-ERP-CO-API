"""应收凭证重做用例（arap_voucher_redo）的挑单和回读 SQL。

只读；标识符是常量。外部业务号只接受 AR 加数字（safe_pz），科目编码只接受 [0-9A-Za-z]（safe_account），摘要只接受
不含引号、控制字符的短文本（_DIGEST），再拼进 SQL。每条 SQL 输出 ROW:<值>。
"""

from __future__ import annotations

import re

from co.e2e.casespec.arap_voucher_income_sql import safe_account
from co.e2e.casespec.arap_voucher_merge_sql import safe_pz

_DIGEST = re.compile(r"^[^'\x00-\x1f]{1,60}\Z")
# 按外部业务号找凭证的键（同桥：GL_accvouch.coutno_id）。
_KEY = "(SELECT TOP (1) k.iyear AS y, k.iperiod AS p, k.csign AS s, k.ino_id AS n FROM dbo.GL_accvouch AS k WHERE k.coutno_id = N'{pz}')"


def safe_digest(raw: str) -> str:
    if _DIGEST.fullmatch(raw or "") is None:
        raise ValueError("摘要不合法")
    return raw


def _one(expr: str, frm: str = "") -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v" + ("\n" + frm if frm else "") + ";\n"


def key_sql(pz: str) -> str:
    """凭证键：年|期间|类别|凭证号（按外部业务号；找不到为空）。重做前后应相同（原号保存）；行数可以变（改写收入科目会拆行）。"""
    safe = safe_pz(pz)
    expr = (
        "CONVERT(varchar(6), MAX(g.iyear)) + N'|' + CONVERT(varchar(4), MAX(g.iperiod)) + N'|' + MAX(g.csign) + N'|'"
        " + CONVERT(varchar(12), MAX(g.ino_id))"
    )
    return _one(f"ISNULL({expr}, N'')", f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}'")


def totals_sql(pz: str) -> str:
    """借方合计|贷方合计|往来行（受控科目行的分录号、科目、借方金额、客户）的校验和（按外部业务号）。重做前后应相同。"""
    safe = safe_pz(pz)
    controlled = (
        "(SELECT CHECKSUM_AGG(BINARY_CHECKSUM(a.inid, a.ccode, CONVERT(decimal(28,2), a.md), a.ccus_id))"
        " FROM dbo.GL_accvouch AS a INNER JOIN dbo.code AS c ON c.iyear = a.iyear AND c.ccode = a.ccode"
        f" WHERE a.coutno_id = N'{safe}' AND LTRIM(RTRIM(ISNULL(c.cother, N''))) <> N'')"
    )
    sums = f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}')"
    expr = (
        f"CONVERT(varchar(40), (SELECT CONVERT(decimal(28,2), ISNULL(SUM(g.md), 0)) {sums}) + N'|'"
        f" + CONVERT(varchar(40), (SELECT CONVERT(decimal(28,2), ISNULL(SUM(g.mc), 0)) {sums}) + N'|'"
        f" + CONVERT(varchar(20), ISNULL({controlled}, 0))"
    )
    return _one(expr)


def state_sql(pz: str) -> str:
    """凭证和引用它的单据的指纹：凭证行（含内部主键）、GL_CodeRemark、往来明细、发票表体线索号的校验和，加上总账外部业务号计数。
    预演前后应完全相同（预演不写任何东西、不调用凭证导入）。"""
    safe = safe_pz(pz)
    key = _KEY.format(pz=safe)
    expr = (
        "CONVERT(varchar(20), ISNULL((SELECT CHECKSUM_AGG(BINARY_CHECKSUM(g.i_id, g.inid, g.ccode, g.md, g.mc, g.cdigest,"
        " g.nd_s, g.nc_s, g.coutno_id, g.coutsysname, g.coutid, g.ccodecontrol, g.bvouchmoneyhold, g.iprice, g.cbill))"
        f" FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}'), 0))\n"
        f"  + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.GL_CodeRemark AS r INNER JOIN {key} AS k"
        " ON r.iyear = k.y AND r.iPeriod = k.p AND r.csign = k.s AND r.iNo_id = k.n))\n"
        "  + N'|' + CONVERT(varchar(20), ISNULL((SELECT CHECKSUM_AGG(BINARY_CHECKSUM(d.Auto_ID, d.cPZid, d.ino_id, d.iGLno_id,"
        f" d.cGLSign, d.isignseq)) FROM dbo.Ar_Detail AS d WHERE d.cPZid = N'{safe}'), 0))\n"
        "  + N'|' + CONVERT(varchar(20), ISNULL((SELECT MAX(n.iCancelNo) FROM dbo.Ap_CancelNo AS n"
        " WHERE n.cType = N'PZ' AND n.cFlag = N'GL'), 0))"
    )
    return _one(expr)


def parity_sql(pz: str) -> str:
    """重做后与 U8 制单逐列一致的问题数（0 表示都对）：
    来源列（coutsysname / coutsign 为 AR、coutbillsign 为 26 / 27、coutid 是引用本凭证的发票号、bvouchAddordele=1、
    doutdate = 发票日期）、按科目受控系统的 ccodecontrol / bvalueedit / bPCSedit / bCusSupInput、bvouchmoneyhold 与 iprice 为 0、
    ctext1 / ctext2 为 NULL；GL_CodeRemark 每行一条；往来明细 ino_id 指向本凭证同科目的行。没有凭证行时 99。"""
    safe = safe_pz(pz)
    key = _KEY.format(pz=safe)
    other = "LTRIM(RTRIM(ISNULL(c.cother, N'')))"
    edit = f"CASE WHEN {other} = N'' THEN 1 ELSE 0 END"
    row_ok = (
        "ISNULL(g.coutsysname, N'') = N'AR' AND ISNULL(g.coutsign, N'') = N'AR' AND g.coutbillsign IN (N'26', N'27')"
        " AND CONVERT(int, ISNULL(g.bvouchAddordele, 0)) = 1 AND g.doutdate = h.dDate"
        f" AND ISNULL(g.ccodecontrol, N'') = CASE WHEN {other} = N'' THEN N'! AR AP #' ELSE UPPER({other}) END"
        f" AND CONVERT(int, ISNULL(g.bvalueedit, 9)) = {edit} AND CONVERT(int, ISNULL(g.bPCSedit, 9)) = {edit}"
        f" AND CONVERT(int, ISNULL(g.bCusSupInput, 9)) = {edit}"
        " AND CONVERT(int, ISNULL(g.bvouchmoneyhold, 1)) = 0 AND ISNULL(g.iprice, 0) = 0"
        " AND g.ctext1 IS NULL AND g.ctext2 IS NULL"
    )
    expr = (
        "CONVERT(varchar(12), ISNULL(\n"
        f"  (SELECT SUM(CASE WHEN {row_ok} THEN 0 ELSE 1 END)\n"
        "   FROM dbo.GL_accvouch AS g LEFT JOIN dbo.code AS c ON c.iyear = g.iyear AND c.ccode = g.ccode\n"
        "   LEFT JOIN dbo.SaleBillVouch AS h ON h.cSBVCode = g.coutid AND h.cVouchType = g.coutbillsign\n"
        f"   WHERE g.coutno_id = N'{safe}'), 99)\n"
        f"  + ABS((SELECT COUNT(*) FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}')\n"
        f"    - (SELECT COUNT(*) FROM dbo.GL_CodeRemark AS r INNER JOIN {key} AS k"
        " ON r.iyear = k.y AND r.iPeriod = k.p AND r.csign = k.s AND r.iNo_id = k.n))\n"
        f"  + (SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE d.cPZid = N'{safe}' AND d.cProcStyle = d.cVouchType\n"
        "     AND NOT EXISTS (SELECT 1 FROM dbo.GL_accvouch AS a WHERE a.coutno_id = d.cPZid AND a.inid = d.ino_id"
        " AND a.ccode = d.cCode)))"
    )
    return _one(expr)


def digest_sql(pz: str, digest: str) -> str:
    """凭证行里摘要不是 digest 的行数（0 表示整张都改了）；没有凭证行时 99。"""
    safe = safe_pz(pz)
    expr = (
        "CONVERT(varchar(12), CASE WHEN COUNT(*) = 0 THEN 99"
        f" ELSE SUM(CASE WHEN ISNULL(g.cdigest, N'') = N'{safe_digest(digest)}' THEN 0 ELSE 1 END) END)"
    )
    return _one(expr, f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}'")


def account_rows_sql(pz: str, account: str) -> str:
    """凭证里科目为 account 的贷方行数。"""
    safe = safe_pz(pz)
    expr = "CONVERT(varchar(12), COUNT(*))"
    frm = (
        f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}' AND g.ccode = N'{safe_account(account)}'"
        " AND ISNULL(g.mc, 0) <> 0"
    )
    return _one(expr, frm)


def other_pick_sql() -> str:
    """一张不是销售发票生成的应收凭证（来源收款单 48）：未记账、未审核、未出纳签字、没有被打开，总账期间和应收月份未结账。
    输出外部业务号；没有时为空。"""
    inner = (
        "SELECT TOP (1) g.coutno_id FROM dbo.GL_accvouch AS g\n"
        "  JOIN dbo.GL_mend AS m ON m.iyear = g.iyear AND m.iperiod = g.iperiod\n"
        "  WHERE g.coutsysname = N'AR' AND g.coutbillsign = N'48' AND g.coutno_id LIKE N'AR%'\n"
        "    AND ISNULL(g.ibook, 0) = 0 AND ISNULL(g.ccheck, N'') = N'' AND ISNULL(g.ccashier, N'') = N''\n"
        "    AND ISNULL(m.bflag, 0) = 0 AND ISNULL(m.bflag_AR, 0) = 0\n"
        "    AND EXISTS (SELECT 1 FROM dbo.Ar_Detail AS d WHERE d.cPZid = g.coutno_id)\n"
        "    AND NOT EXISTS (SELECT 1 FROM dbo.GL_mvcontrol AS v WHERE v.iperiod = g.iperiod AND v.csign = g.csign"
        " AND v.ino_id = g.ino_id)\n"
        "  ORDER BY g.iyear DESC, g.iperiod DESC, g.ino_id DESC"
    )
    return _one(f"ISNULL(({inner}), N'')")


def voucher_redo_samples() -> list[tuple[str, str]]:
    pz = "AR0000000000001"
    return [
        ("avr-key", key_sql(pz)),
        ("avr-totals", totals_sql(pz)),
        ("avr-state", state_sql(pz)),
        ("avr-parity", parity_sql(pz)),
        ("avr-digest", digest_sql(pz, "CO桥回归重做")),
        ("avr-account-rows", account_rows_sql(pz, "600101")),
        ("avr-other-pick", other_pick_sql()),
    ]
