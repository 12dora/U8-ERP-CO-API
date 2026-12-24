"""发票 + 应收单合并制单用例（arap_voucher_bill）的挑单与回读 SQL。

只读；标识符是常量。主键只接受正整数（safe_id），客户编码只接受 [0-9A-Za-z._-]（safe_lot），外部业务号只接受 AR 加数字（safe_pz）。
造票与删票沿用 arap_gl_edit_mixed_sql 的克隆 SQL。
"""

from __future__ import annotations

from co.e2e.account_values import HOME_SQL
from co.e2e.casespec.arap_voucher_merge_sql import safe_pz
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot

PICK_WIDTH = 9


def _money(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(28,2), ISNULL({expr}, 0)))"


def pick_sql(year: int) -> str:
    """本年已制单的外币蓝字发票（往来科目核算该外币），配账套里同币种、两行本币对方科目的手工应收单作样子。
    返回 SBVID|客户|币种|汇率|往来科目|对方科目一|对方科目二|部门|业务员。"""
    if type(year) is not int or not 1000 <= year <= 9999:
        raise ValueError("年度不对")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + LTRIM(RTRIM(h.cCusCode)) + N'|' + h.cexch_name + N'|'
  + CONVERT(varchar(40), CONVERT(decimal(28,8), h.iExchRate)) + N'|' + LTRIM(RTRIM(d.cCode)) + N'|' + n.c1 + N'|' + n.c2 + N'|'
  + n.dep + N'|' + n.psn AS v
FROM dbo.SaleBillVouch AS h
JOIN dbo.Ar_Detail AS d ON d.cFlag = N'AR' AND d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode AND d.cProcStyle = d.cVouchType
JOIN dbo.code AS k ON k.iyear = {year} AND k.ccode = d.cCode AND k.bend = 1 AND k.cexch_name = h.cexch_name
CROSS APPLY (
  SELECT TOP (1) MIN(LTRIM(RTRIM(b.cCode))) AS c1, MAX(LTRIM(RTRIM(b.cCode))) AS c2,
    LTRIM(RTRIM(ISNULL(MAX(b.cDeptCode), ISNULL(v.cDeptCode, N'')))) AS dep,
    LTRIM(RTRIM(ISNULL(MAX(b.cPerson), ISNULL(v.cPerson, N'')))) AS psn
  FROM dbo.Ap_Vouch AS v
  JOIN dbo.Ap_Vouchs AS b ON b.cLink = v.cLink
  JOIN dbo.code AS c ON c.iyear = {year} AND c.ccode = b.cCode AND c.bend = 1 AND ISNULL(c.bclose, 0) = 0
    AND ISNULL(c.cexch_name, N'') = N'' AND c.bcus = 0 AND c.bsup = 0 AND c.bitem = 0
  WHERE v.cFlag = N'AR' AND v.cVouchType = N'R0' AND v.cexch_name = h.cexch_name AND ISNULL(v.bStartFlag, 0) = 0
  GROUP BY v.Auto_ID, v.cDeptCode, v.cPerson
  HAVING COUNT(*) = 2 AND MIN(b.cCode) <> MAX(b.cCode)
  ORDER BY v.Auto_ID DESC
) AS n
WHERE YEAR(h.dDate) = {year} AND h.cexch_name <> {HOME_SQL} AND ISNULL(h.iExchRate, 0) > 0
  AND ISNULL(h.bReturnFlag, 0) = 0 AND ISNULL(h.bFirst, 0) = 0
  AND ISNULL(h.cChecker, N'') <> N'' AND ISNULL(h.cInvalider, N'') = N'' AND ISNULL(d.cPZid, N'') LIKE N'AR%'
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cVouchType = h.cVouchType AND x.cVouchID = h.cSBVCode AND x.cProcStyle = N'XJ')
ORDER BY h.SBVID DESC;
"""


def ledger_sql(cus: str, sbv: str) -> str:
    """现状：该客户应收明细行数、本币余额、原币余额、应收单张数、凭证行数，发票的应收审核人与带线索号的行数。"""
    code = safe_lot(cus)
    doc = safe_id(sbv)
    rows = f"FROM dbo.Ar_Detail AS d WHERE d.cFlag = N'AR' AND d.cDwCode = N'{code}'"
    parts = (
        f"(SELECT CONVERT(varchar(12), COUNT(*)) {rows})",
        f"(SELECT {_money('SUM(d.iDAmount - d.iCAmount)')} {rows})",
        f"(SELECT {_money('SUM(d.iDAmount_f - d.iCAmount_f)')} {rows})",
        f"(SELECT CONVERT(varchar(12), COUNT(*)) FROM dbo.Ap_Vouch AS v WHERE v.cFlag = N'AR' AND v.cDwCode = N'{code}')",
        f"(SELECT CONVERT(varchar(12), COUNT(*)) FROM dbo.GL_accvouch AS g WHERE g.ccus_id = N'{code}')",
        f"(SELECT ISNULL(h.cVerifier, N'') FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {doc})",
        f"(SELECT CONVERT(varchar(12), COUNT(*)) FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {doc} AND ISNULL(b.cClue, N'') <> N'')",
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + "\n  + N'|' + ".join(parts) + " AS v;\n"


def lines_sql(pz: str) -> str:
    """凭证分录（按分录号）：来源单据类型|科目|借|贷|币种|原币借|原币贷|汇率|客户|摘要。"""
    source, cur = "ISNULL(g.coutbillsign, N'')", "ISNULL(g.cexch_name, N'')"
    rate = "CONVERT(varchar(40), CONVERT(decimal(28,10), ISNULL(g.nfrat, 0)))"
    tail = [rate, "ISNULL(g.ccus_id, N'')", "ISNULL(g.cdigest, N'')"]
    cols = " + N'|' + ".join([source, "g.ccode", _money("g.md"), _money("g.mc"), cur, _money("g.md_f"), _money("g.mc_f"), *tail])
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {cols} AS v\nFROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe_pz(pz)}' ORDER BY g.inid;\n"


def marks_sql(pz: str) -> str:
    """引用该外部业务号的往来明细，按来源单据和 ino_id 汇总，连同 ino_id 指向的分录：
    单据类型|单号|ino_id|科目|客户|本币借方|原币借方|分录来源类型|分录来源单号|分录科目|分录客户|分录借方|分录原币借方。"""
    own = ["d.cVouchType", "d.cVouchID", "CONVERT(varchar(12), ISNULL(d.ino_id, 0))", "d.cCode", "d.cDwCode"]
    line = [f"ISNULL(MAX({col}), N'')" for col in ("g.coutbillsign", "g.coutid", "g.ccode", "g.ccus_id")]
    cols = [*own, _money("SUM(d.iDAmount)"), _money("SUM(d.iDAmount_f)"), *line, _money("MAX(g.md)"), _money("MAX(g.md_f)")]
    frm = (
        "FROM dbo.Ar_Detail AS d\nLEFT JOIN dbo.GL_accvouch AS g ON g.coutno_id = d.cPZid AND g.inid = d.ino_id\n"
        f"WHERE d.cPZid = N'{safe_pz(pz)}' GROUP BY d.cVouchType, d.cVouchID, d.ino_id, d.cCode, d.cDwCode ORDER BY d.cVouchType, d.ino_id"
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + " + N'|' + ".join(cols) + f" AS v\n{frm};\n"


def numbers_sql() -> str:
    """应收单（卡片 R0）的编号历史：每个种子一行 种子|已取到的流水号。"""
    expr = "ISNULL(h.cSeed, N'') + N'|' + CONVERT(varchar(40), h.cNumber)"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.VoucherHistory AS h WHERE h.CardNumber = N'R0' ORDER BY h.cSeed;\n"


def refs_sql(sbv: str) -> str:
    """发票上还剩的账务引用数：往来明细、凭证分录（来源单号等于发票号，或发票号加空格开头）、表体线索号、应收审核。0 才能删。"""
    doc = safe_id(sbv)
    head = f"FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {doc}"
    parts = (
        "(SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE (d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode)"
        " OR (d.cCoVouchType = h.cVouchType AND d.cCoVouchID = h.cSBVCode))",
        "(SELECT COUNT(*) FROM dbo.GL_accvouch AS g WHERE g.coutbillsign = h.cVouchType"
        " AND (g.coutid = h.cSBVCode OR LEFT(g.coutid, LEN(h.cSBVCode) + 1) = h.cSBVCode + N' '))",
        "(SELECT COUNT(*) FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = h.SBVID AND ISNULL(b.cClue, N'') <> N'')",
        "(CASE WHEN ISNULL(h.cVerifier, N'') = N'' THEN 0 ELSE 1 END)",
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(12), " + "\n  + ".join(parts) + f") AS v\n{head};\n"


def voucher_bill_samples() -> list[tuple[str, str]]:
    pz = "AR0000000000001"
    return [
        ("arap-voucher-bill-pick", pick_sql(2026)),
        ("arap-voucher-bill-ledger", ledger_sql("C900001", "100")),
        ("arap-voucher-bill-lines", lines_sql(pz)),
        ("arap-voucher-bill-marks", marks_sql(pz)),
        ("arap-voucher-bill-numbers", numbers_sql()),
        ("arap-voucher-bill-refs", refs_sql("100")),
    ]
