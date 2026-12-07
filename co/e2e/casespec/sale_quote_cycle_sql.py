"""销售报价单写入循环（sale_quote_cycle）的回读 SQL。

只读；id 只接受正整数（safe_id），再拼进 SQL。每行返回 ROW:a|b|…，没有行返回空。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({expr}, 0)))"


def quote_lines_sql(quote_id: str) -> str:
    """报价单各行（按 AutoID）：AutoID|iQuantity|累计订货数量 fdhquantity|价税合计 iSum。"""
    expr = (
        "CONVERT(varchar(20), d.AutoID) + N'|' + " + _qty("d.iQuantity") + " + N'|' + " + _qty("d.fdhquantity")
        + " + N'|' + " + _qty("d.iSum")
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n"
        f"FROM dbo.SA_QuoDetails AS d WHERE d.ID = {safe_id(quote_id)} ORDER BY d.AutoID;\n"
    )


def order_link_sql(order_id: str, quote_id: str) -> str:
    """销售订单上指回该报价单的行：iQuoID（报价单行 AutoID）|iQuantity，报价单号 cQuoCode 须与报价单一致。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), s.iQuoID) + N'|' + " + _qty("s.iQuantity") + " AS v\n"
        "FROM dbo.SO_SODetails AS s JOIN dbo.SA_QuoDetails AS d ON d.AutoID = s.iQuoID"
        " JOIN dbo.SA_QuoMain AS m ON m.ID = d.ID AND m.cCode = s.cQuoCode"
        f" WHERE s.ID = {safe_id(order_id)} AND m.ID = {safe_id(quote_id)} ORDER BY s.iSOsID;\n"
    )


def sale_quote_cycle_samples() -> list[tuple[str, str]]:
    return [
        ("quote-lines", quote_lines_sql("100")),
        ("quote-link", order_link_sql("100", "101")),
    ]
