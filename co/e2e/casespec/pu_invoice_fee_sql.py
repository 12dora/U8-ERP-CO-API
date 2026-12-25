"""运费发票用例（pu_invoice_fee）的回读 SQL。只读；id 只接受正整数（safe_id）再拼进 SQL。"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot


def _money(column: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL({column}, 0)))"


def rows_sql(doc: int) -> str:
    """每行一条：行主键|费用标志|扣税类别|数量|无税金额|税额|价税合计|本币价税合计。"""
    parts = (
        "CONVERT(varchar(20), b.ID)",
        "CONVERT(varchar(5), CONVERT(int, ISNULL(b.bExBill, 0)))",
        "CONVERT(varchar(5), CONVERT(int, ISNULL(h.iDiscountTaxType, 0)))",
        "CONVERT(varchar(20), CONVERT(int, ISNULL(b.iPBVQuantity, 0)))",
        _money("b.iOriMoney"), _money("b.iOriTaxPrice"), _money("b.iOriSum"), _money("b.iSum"),
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + " + "\n  + N'|' + ".join(parts) + " AS v\n"
        "FROM dbo.PurBillVouchs AS b JOIN dbo.PurBillVouch AS h ON h.PBVID = b.PBVID\n"
        f"WHERE h.PBVID = {safe_id(str(doc))}\nORDER BY b.ID;\n"
    )


def first_line_sql(doc: int) -> str:
    """发票号|第一行主键。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + LTRIM(RTRIM(h.cPBVCode)) + N'|' + CONVERT(varchar(20), MIN(b.ID)) AS v\n"
        "FROM dbo.PurBillVouch AS h JOIN dbo.PurBillVouchs AS b ON b.PBVID = h.PBVID\n"
        f"WHERE h.PBVID = {safe_id(str(doc))}\nGROUP BY h.cPBVCode;\n"
    )


def other_vendor_sql(vendor: str) -> str:
    """编码最小的另一个未停用供应商。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LTRIM(RTRIM(v.cVenCode)) AS v\nFROM dbo.Vendor AS v\n"
        f"WHERE v.cVenCode <> N'{safe_lot(vendor)}' AND v.dEndDate IS NULL\nORDER BY v.cVenCode;\n"
    )


def pu_invoice_fee_samples() -> list[tuple[str, str]]:
    return [
        ("pu-invoice-fee-rows", rows_sql(100)),
        ("pu-invoice-fee-first-line", first_line_sql(100)),
        ("pu-invoice-fee-other-vendor", other_vendor_sql("V900001")),
    ]
