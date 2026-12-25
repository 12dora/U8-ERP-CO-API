"""供应商存货调价单用例的回读语句：供应商存货价格表 Ven_Inv_Price。"""

from __future__ import annotations


def price_sql(price_id: int) -> str:
    """一行价格：含税单价|无税单价|失效日期（空为 -）。没有这一行时没有结果。"""
    return (
        "SELECT N'ROW:' + CONVERT(nvarchar(40), CONVERT(decimal(18, 4), v.iTaxUnitPrice)) + N'|' "
        "+ CONVERT(nvarchar(40), CONVERT(decimal(18, 4), v.iUnitPrice)) + N'|' "
        "+ ISNULL(CONVERT(nvarchar(10), v.dDisableDate, 23), N'-') "
        f"FROM dbo.Ven_Inv_Price AS v WHERE v.Autoid = {int(price_id)}"
    )


def same_count_sql(price_id: int) -> str:
    """与该价格行供应商、存货、币种、生效日期、供应类型、数量下限都相同的价格行数。"""
    return (
        "SELECT N'ROW:' + CONVERT(nvarchar(20), COUNT(*)) FROM dbo.Ven_Inv_Price AS v INNER JOIN dbo.Ven_Inv_Price AS o "
        "ON o.cVenCode = v.cVenCode AND o.cInvCode = v.cInvCode AND o.cExch_Name = v.cExch_Name "
        "AND o.dEnableDate = v.dEnableDate AND o.iSupplyType = v.iSupplyType AND o.iLowerLimit = v.iLowerLimit "
        f"WHERE v.Autoid = {int(price_id)}"
    )


def vendor_price_adjust_samples() -> list[tuple[str, str]]:
    return [("vendor_price_adjust price", price_sql(1)), ("vendor_price_adjust same", same_count_sql(1))]
