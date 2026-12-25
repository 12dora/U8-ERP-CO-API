"""采购入库单修改用例（pu_receipt_edit）的挑单与回读 SQL。只读，都返回 ROW:a|b|…；id 只接受正整数（safe_id）。"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

LINE_COLS = 9


def _num(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL({expr}, 0)))"


def foreign_currency_sql() -> str:
    """一种按乘法折算（bcal=1）的外币名称。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + f.cexch_name AS v\nFROM dbo.foreigncurrency AS f"
        "\nWHERE ISNULL(f.iotherused, 0) <> -1 AND f.bcal = 1\nORDER BY f.i_id;\n"
    )


def receipt_lines_sql(doc: int) -> str:
    """入库行：AutoID|来源到货行 iArrsId|数量|原币单价|原币无税金额|原币价税合计|本币单价|本币无税金额|本币价税合计。"""
    cells = " + N'|' + ".join(
        _num("b." + name) for name in ("iQuantity", "iOriCost", "iOriMoney", "ioriSum", "iUnitCost", "iPrice", "iSum")
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) + N'|' + CONVERT(varchar(20), ISNULL(b.iArrsId, 0))"
        f" + N'|' + {cells} AS v\nFROM dbo.rdrecords01 AS b\nWHERE b.ID = {safe_id(str(doc))}\nORDER BY b.AutoID;\n"
    )


def home_price_sql(line: int) -> str:
    """入库行的本币单价，6 位小数。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(40), CONVERT(decimal(18,6), ISNULL(b.iUnitCost, 0))) AS v"
        f"\nFROM dbo.rdrecords01 AS b\nWHERE b.AutoID = {safe_id(str(line))};\n"
    )


def receipt_head_sql(doc: int) -> str:
    """入库单表头：红字标记|到货单号（空写 -）|检验单号（空写 -）|备注。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(5), CONVERT(int, ISNULL(h.bredvouch, 0)))"
        " + N'|' + ISNULL(NULLIF(h.cARVCode, N''), N'-') + N'|' + ISNULL(NULLIF(h.cChkCode, N''), N'-')"
        f" + N'|' + ISNULL(h.cMemo, N'') AS v\nFROM dbo.RdRecord01 AS h\nWHERE h.ID = {safe_id(str(doc))};\n"
    )


def return_line_sql(doc: int) -> str:
    """采购退货单第一行：Autoid|合格入库数量 fValidInQuan。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + CONVERT(varchar(20), s.Autoid) + N'|' + "
        f"{_num('s.fValidInQuan')} AS v\nFROM dbo.PU_ArrivalVouchs AS s\nWHERE s.ID = {safe_id(str(doc))}\nORDER BY s.Autoid;\n"
    )


def pu_receipt_edit_samples() -> list[tuple[str, str]]:
    return [
        ("pu-receipt-currency", foreign_currency_sql()),
        ("pu-receipt-lines", receipt_lines_sql(100)),
        ("pu-receipt-home-price", home_price_sql(100)),
        ("pu-receipt-head", receipt_head_sql(100)),
        ("pu-receipt-return", return_line_sql(100)),
    ]
