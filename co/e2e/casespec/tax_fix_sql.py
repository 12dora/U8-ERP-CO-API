"""销售发票行税额拆分修正（tax_fix）的回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id）再拼进 SQL。挑单沿用 dispatch_add_sql.pick_sql（样例在那里登记）。
金额统一 decimal(18,2) 文本，数量、单价 decimal(30,10) 文本。
"""

from __future__ import annotations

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


def tax_fix_samples() -> list[tuple[str, str]]:
    return [
        ("tf-lines", tf_lines_sql("100")),
        ("tf-state", tf_state_sql("100")),
    ]
