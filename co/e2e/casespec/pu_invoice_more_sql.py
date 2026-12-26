"""采购发票多来源、参照订单、无来源新增与到货单自定义项用例（pu_invoice_more）的回读 SQL。

只读。每条返回一行 ROW:a|b|…；id 只接受正整数（safe_id）再拼进 SQL。
"""

from __future__ import annotations

from co.e2e.casespec.openings_pu_sql import pu_start_sql
from co.e2e.casespec.stock_misc_sql import safe_id

INVOICE_COLS = 7
ARRIVAL_COLS = 3


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({expr}, 0)))"


def invoice_sql(doc: int) -> str:
    """采购发票：红字标志|行数|数量合计|本币价税合计与 round(原币 × 汇率, 2) 的最大差|带来源的行数|表头 cDefine1|第一行 cDefine22。"""
    expr = " + N'|' + ".join((
        "CONVERT(varchar(5), MAX(CONVERT(int, ISNULL(h.bNegative, 0))))",
        "CONVERT(varchar(10), COUNT(*))",
        _num("SUM(b.iPBVQuantity)"),
        _num("MAX(ABS(ROUND(ISNULL(b.iOriSum, 0) * ISNULL(h.cExchRate, 1), 2) - ISNULL(b.iSum, 0)))"),
        "CONVERT(varchar(10), SUM(CASE WHEN ISNULL(b.RdsId, 0) <> 0 OR ISNULL(b.iPOsID, 0) <> 0 THEN 1 ELSE 0 END))",
        "ISNULL(MAX(h.cDefine1), N'')",
        "ISNULL(MAX(b.cDefine22), N'')",
    ))
    frm = f"FROM dbo.PurBillVouch AS h JOIN dbo.PurBillVouchs AS b ON b.PBVID = h.PBVID WHERE h.PBVID = {safe_id(str(doc))}"
    return _one(expr, frm)


def billed_sql(line: int) -> str:
    """入库行的累计开票数量。"""
    return _one(_num("b.iSumBillQuantity"), f"FROM dbo.rdrecords01 AS b WHERE b.AutoID = {safe_id(str(line))}")


def invoice_line_sql(doc: int, rds: int) -> str:
    """采购发票里参照某入库行的发票行 ID。"""
    frm = f"FROM dbo.PurBillVouchs AS b WHERE b.PBVID = {safe_id(str(doc))} AND b.RdsId = {safe_id(str(rds))}"
    return _one("CONVERT(varchar(20), MIN(b.ID))", frm)


def order_billed_sql(line: int) -> str:
    """采购订单行的累计开票数量。"""
    return _one(_num("d.iInvQTY"), f"FROM dbo.PO_Podetails AS d WHERE d.ID = {safe_id(str(line))}")


def arrival_sql(doc: int) -> str:
    """到货单：表头 cDefine1|表头备注|第一行 cDefine22。"""
    expr = "ISNULL(MAX(h.cDefine1), N'') + N'|' + ISNULL(MAX(h.cMemo), N'') + N'|' + ISNULL(MAX(s.cDefine22), N'')"
    frm = f"FROM dbo.PU_ArrivalVouch AS h JOIN dbo.PU_ArrivalVouchs AS s ON s.ID = h.ID WHERE h.ID = {safe_id(str(doc))}"
    return _one(expr, frm)


def pu_invoice_more_samples() -> list[tuple[str, str]]:
    return [
        ("pu-invoice-more-invoice", invoice_sql(100)),
        ("pu-invoice-more-billed", billed_sql(100)),
        ("pu-invoice-more-order-billed", order_billed_sql(100)),
        ("pu-invoice-more-arrival", arrival_sql(100)),
        ("pu-invoice-more-pu-start", pu_start_sql()),
    ]
