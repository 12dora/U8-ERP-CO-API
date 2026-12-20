"""销售发票行税额拆分修正（tax_fix）的回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id）再拼进 SQL。挑单沿用 dispatch_add_sql.pick_sql（样例在那里登记）。
金额统一 decimal(18,2) 文本，数量、单价 decimal(30,10) 文本。
"""

from __future__ import annotations

from co.e2e.casespec.sale_out_joint_update_sql import closed_month_sql
from co.e2e.casespec.stock_misc_sql import safe_id

# 发票行一行的列（顺序即 tf_lines_sql 的输出顺序）：主键、数量、价税合计、无税金额、税额、本币价税合计、本币无税金额、
# 本币税额、无税单价、含税单价、本币无税单价、报价。
LINE_COLS = (
    "id", "qty", "isum", "imoney", "itax", "inatsum", "inatmoney", "inattax",
    "iunitprice", "itaxunitprice", "inatunitprice", "iquotedprice",
)
_MONEY = ("b.iSum", "b.iMoney", "b.iTax", "b.iNatSum", "b.iNatMoney", "b.iNatTax")
_PRICE = ("b.iUnitPrice", "b.iTaxUnitPrice", "b.iNatUnitPrice", "b.iQuotedPrice")


def _money(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL({expr}, 0)))"


def _exact(expr: str) -> str:
    return f"CONVERT(varchar(48), CONVERT(decimal(30,10), ISNULL({expr}, 0)))"


def tf_lines_sql(inv: str) -> str:
    """发票每一行（按 AutoID）：LINE_COLS 各列，用 | 连接。"""
    parts = ["CONVERT(varchar(20), b.AutoID)", _exact("b.iQuantity")]
    parts += [_money(col) for col in _MONEY]
    parts += [_exact(col) for col in _PRICE]
    expr = " + N'|' + ".join(parts)
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n"
        f"FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(inv)} ORDER BY b.AutoID;\n"
    )


def tf_state_sql(inv: str) -> str:
    """发票状态：复核人|应收审核人|本发票的应收明细行数。"""
    ref = safe_id(inv)
    expr = (
        "LTRIM(RTRIM(ISNULL(h.cChecker, N''))) + N'|' + LTRIM(RTRIM(ISNULL(h.cVerifier, N''))) + N'|' + "
        "CONVERT(varchar(20), (SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE d.cFlag = N'AR'"
        " AND d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode))"
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + f" AS v\nFROM dbo.SaleBillVouch AS h WHERE h.SBVID = {ref};\n"


def tf_closed_pick_sql(year: str, month: str) -> str:
    """指定自然年月里本位币（汇率 1）、未作废、未应收审核、无应收明细、未制单的蓝字销售发票（至少一行可调 0.01）：SBVID|日期。"""
    yr = safe_id(year)
    mo = safe_id(month)
    if not (1 <= int(mo) <= 12):
        raise ValueError("月份不合法")
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + CONVERT(varchar(10), h.dDate, 23) AS v\n"
        "FROM dbo.SaleBillVouch AS h\n"
        f"WHERE YEAR(h.dDate) = {yr} AND MONTH(h.dDate) = {mo}\n"
        "  AND h.cVouchType IN (N'26', N'27')\n"
        "  AND ISNULL(h.bReturnFlag, 0) = 0\n"
        "  AND LTRIM(RTRIM(ISNULL(h.cInvalider, N''))) = N''\n"
        "  AND LTRIM(RTRIM(ISNULL(h.cVerifier, N''))) = N''\n"
        "  AND ISNULL(h.iExchRate, 0) = 1\n"
        "  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS d WHERE d.cFlag = N'AR'"
        " AND d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode)\n"
        "  AND NOT EXISTS (SELECT 1 FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = h.SBVID"
        " AND (ISNULL(b.cClue, N'') <> N'' OR ISNULL(b.cPZNum, N'') <> N''))\n"
        "  AND EXISTS (SELECT 1 FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = h.SBVID"
        " AND ISNULL(b.iSum, 0) >= 0.01 AND ISNULL(b.iNatSum, 0) >= 0.01"
        " AND ISNULL(b.iMoney, 0) >= 0 AND ISNULL(b.iMoney, 0) <= ISNULL(b.iSum, 0)"
        " AND ISNULL(b.iMoney, 0) <= ISNULL(b.iNatSum, 0) AND ISNULL(b.iMoney, 0) < 1000000000000)\n"
        "ORDER BY h.SBVID DESC;\n"
    )


def tax_fix_samples() -> list[tuple[str, str]]:
    return [
        ("tf-lines", tf_lines_sql("100")),
        ("tf-state", tf_state_sql("100")),
        ("tf-closed-months", closed_month_sql("bflag_SA", limit=12)),
        ("tf-closed-pick", tf_closed_pick_sql("2026", "2")),
    ]
