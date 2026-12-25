"""应收凭证重做用例（arap_voucher_redo）的挑单和回读 SQL。

只读；标识符是常量。外部业务号只接受 AR 加数字（safe_pz），科目编码只接受 [0-9A-Za-z]（safe_account），摘要只接受
不含引号、控制字符的短文本（_DIGEST），再拼进 SQL。每条 SQL 输出 ROW:<值>。
"""

from __future__ import annotations

import re

from co.e2e.casespec.arap_voucher_income_sql import safe_account
from co.e2e.casespec.arap_voucher_merge_sql import safe_pz
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _SAFE, _avail, _sale_inv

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


def split_pick_sql() -> str:
    """一张往来明细分在两个科目上的现有本位币销售发票：它的客户、销售类型、部门、业务员，和两个科目上各一个可销售存货
    （不管批次，无换算或固定换算；仓库不管货位），可用量存货 A 至少 2、存货 B 至少 1。一行：客户|销售类型|部门|业务员|存货 A|仓库 A|存货 B|仓库 B；没有时无行。"""
    have = _avail("c.cWhCode = w.cWhCode AND c.cInvCode = i.cInvCode AND ISNULL(c.cBatch, N'') = N''")
    head = (("cCusCode", "cus"), ("cSTCode", "st"), ("cDepCode", "dep"), ("cPersonCode", "person"))
    cols = ", ".join(f"LTRIM(RTRIM(h.{col})) AS {name}" for col, name in head)
    safe = " AND ".join(f"LTRIM(RTRIM(ISNULL(h.{col}, N''))) <> N'' AND LTRIM(RTRIM(h.{col})) {_SAFE}" for col, _name in head)
    return f"""SET NOCOUNT ON;
WITH x AS (
  SELECT h.SBVID AS id, LTRIM(RTRIM(d.cCode)) AS acc, {cols},
    LTRIM(RTRIM(i.cInvCode)) AS inv, LTRIM(RTRIM(w.cWhCode)) AS wh, {have} AS qty
  FROM dbo.Ar_Detail AS d
  JOIN dbo.SaleBillVouch AS h ON h.cSBVCode = d.cVouchID AND h.cVouchType = d.cVouchType
  JOIN dbo.SaleBillVouchs AS b ON b.SBVID = h.SBVID AND b.AutoID = d.iBVid
  JOIN dbo.Inventory AS i ON i.cInvCode = b.cInvCode
  JOIN dbo.Warehouse AS w ON ISNULL(w.bWhPos, 0) = 0
    AND EXISTS (SELECT 1 FROM dbo.CurrentStock AS e WHERE e.cWhCode = w.cWhCode AND e.cInvCode = i.cInvCode)
  WHERE d.cFlag = N'AR' AND d.cVouchType IN (N'26', N'27') AND d.cProcStyle = d.cVouchType
    AND h.cexch_name = (SELECT TOP (1) f.cexch_name FROM dbo.foreigncurrency AS f WHERE f.iotherused = -1)
    AND {safe}
    AND {_sale_inv(0, "0, 1")}
    AND {have} >= 1
)
SELECT TOP (1) N'ROW:' + a.cus + N'|' + a.st + N'|' + a.dep + N'|' + a.person + N'|' + a.inv + N'|' + a.wh
  + N'|' + b.inv + N'|' + b.wh AS v
FROM x AS a JOIN x AS b ON b.id = a.id AND b.acc <> a.acc AND b.inv <> a.inv AND a.qty >= 2
ORDER BY a.id DESC, a.inv, a.wh, b.inv, b.wh;
"""


def receivables_sql(inv: str) -> str:
    """发票原始往来明细的往来科目个数。"""
    expr = "CONVERT(varchar(12), COUNT(DISTINCT d.cCode))"
    frm = (
        "FROM dbo.Ar_Detail AS d INNER JOIN dbo.SaleBillVouch AS h ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode\n"
        f"WHERE h.SBVID = {safe_id(inv)} AND d.cProcStyle = d.cVouchType"
    )
    return _one(expr, frm)


def split_state_sql(pz: str) -> str:
    """不符的原始往来明细行数|它们指向的分录数|科目数。相符：ino_id 指向本凭证同科目的分录、来源单据号是该发票、isignseq 是凭证期间。"""
    safe = safe_pz(pz)
    expr = (
        "CONVERT(varchar(12), SUM(CASE WHEN g.inid IS NULL THEN 1 ELSE 0 END)) + N'|'"
        " + CONVERT(varchar(12), COUNT(DISTINCT g.inid)) + N'|' + CONVERT(varchar(12), COUNT(DISTINCT g.ccode))"
    )
    frm = (
        "FROM dbo.Ar_Detail AS d LEFT JOIN dbo.GL_accvouch AS g ON g.coutno_id = d.cPZid AND g.inid = d.ino_id"
        " AND g.ccode = d.cCode AND g.coutid = d.cVouchID AND g.iperiod = d.isignseq\n"
        f"WHERE d.cPZid = N'{safe}' AND d.cProcStyle = d.cVouchType"
    )
    return _one(expr, frm)


def line_items_sql(inv: str) -> str:
    """发票每一行（按 AutoID）：AutoID|存货。"""
    expr = "CONVERT(varchar(20), b.AutoID) + N'|' + LTRIM(RTRIM(b.cInvCode))"
    return _one(expr, f"FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(inv)} ORDER BY b.AutoID")


def detail_entries_sql(pz: str) -> str:
    """每行原始往来明细（按 Auto_ID）和它指向的分录：发票行 AutoID|分录号|明细科目|分录科目|明细借方金额|分录借方金额。
    没有分录号或指不到分录时对应项为空。"""
    expr = (
        "CONVERT(varchar(20), ISNULL(d.iBVid, 0)) + N'|' + ISNULL(CONVERT(varchar(12), d.ino_id), N'')"
        " + N'|' + LTRIM(RTRIM(ISNULL(d.cCode, N''))) + N'|' + LTRIM(RTRIM(ISNULL(g.ccode, N'')))"
        " + N'|' + CONVERT(varchar(40), CONVERT(decimal(28,2), ISNULL(d.iDAmount, 0)))"
        " + N'|' + ISNULL(CONVERT(varchar(40), CONVERT(decimal(28,2), g.md)), N'')"
    )
    frm = (
        "FROM dbo.Ar_Detail AS d LEFT JOIN dbo.GL_accvouch AS g ON g.coutno_id = d.cPZid AND g.inid = d.ino_id\n"
        f"WHERE d.cPZid = N'{safe_pz(pz)}' AND d.cProcStyle = d.cVouchType ORDER BY d.Auto_ID"
    )
    return _one(expr, frm)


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
        ("avr-split-pick", split_pick_sql()),
        ("avr-receivables", receivables_sql("100")),
        ("avr-split-state", split_state_sql(pz)),
        ("avr-line-items", line_items_sql("100")),
        ("avr-detail-entries", detail_entries_sql(pz)),
    ]
