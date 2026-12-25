"""有来源采购与入库单修改及生单改价用例（purchase_sourced_edit）的挑单与回读 SQL。

只读。返回 ROW:a|b|…，id 只接受正整数（safe_id）。
"""

from __future__ import annotations

from co.e2e.account_values import HOME_SQL
from co.e2e.casespec.stock_misc_sql import safe_id


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(expr: str, scale: int = 4) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,{scale}), ISNULL({expr}, 0)))"


def pick_two_invs_sql() -> str:
    """挑出同一仓库下的 2 个不批次、不保质期、免检外购存货（bas_part 里要有物料行，没有时 U8 拒绝下单）：仓库|供应商|部门|采购类型|存货1|存货2。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH invs AS (\n"
        "  SELECT TOP 2 i.cInvCode, ROW_NUMBER() OVER (ORDER BY i.cInvCode) AS rn\n"
        "  FROM dbo.Inventory AS i\n"
        "  WHERE ISNULL(i.bPurchase, 0) = 1 AND ISNULL(i.bInvBatch, 0) = 0\n"
        "    AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bPropertyCheck, 0) = 0\n"
        "    AND ISNULL(i.fInExcess, 0) = 0 AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        "    AND EXISTS (SELECT 1 FROM dbo.bas_part AS p WHERE p.InvCode = i.cInvCode)\n"
        "), wh AS (\n"
        "  SELECT TOP 1 w.cWhCode FROM dbo.Warehouse AS w WHERE ISNULL(w.bWhPos, 0) = 0 ORDER BY w.cWhCode\n"
        "), ven AS (\n"
        "  SELECT TOP 1 v.cVenCode FROM dbo.Vendor AS v\n"
        "  WHERE ISNULL(v.cVenExch_name, N'') IN (N'', " + HOME_SQL + ") AND (v.dEndDate IS NULL OR v.dEndDate > GETDATE())\n"
        "  ORDER BY v.cVenCode\n"
        "), dep AS (\n"
        "  SELECT TOP 1 d.cDepCode FROM dbo.Department AS d WHERE ISNULL(d.bDepEnd, 0) = 1 ORDER BY d.cDepCode\n"
        "), pt AS (\n"
        "  SELECT TOP 1 p.cPTCode FROM dbo.PurchaseType AS p\n"
        "  WHERE NULLIF(LTRIM(RTRIM(ISNULL(p.cRdCode, N''))), N'') IS NOT NULL\n"
        "  ORDER BY ISNULL(p.bDefault, 0) DESC, p.cPTCode\n"
        ")\n"
        "SELECT TOP 1 N'ROW:' + wh.cWhCode + N'|' + ven.cVenCode + N'|' + dep.cDepCode + N'|' + pt.cPTCode\n"
        "  + N'|' + i1.cInvCode + N'|' + i2.cInvCode AS v\n"
        "FROM wh CROSS JOIN ven CROSS JOIN dep CROSS JOIN pt\n"
        "JOIN invs AS i1 ON i1.rn = 1 JOIN invs AS i2 ON i2.rn = 2;\n"
    )


def po_two_lines_sql(poid: int) -> str:
    """采购订单前两行 ID：line1|line2。"""
    doc = safe_id(str(poid))
    expr = "CONVERT(varchar(20), MIN(ID)) + N'|' + CONVERT(varchar(20), MAX(ID))"
    return _one(expr, f"FROM dbo.PO_Podetails WHERE POID = {doc} HAVING COUNT(*) = 2")


def arr_two_lines_sql(arr_id: int) -> str:
    """到货单前两行 Autoid：line1|line2。"""
    doc = safe_id(str(arr_id))
    expr = "CONVERT(varchar(20), MIN(Autoid)) + N'|' + CONVERT(varchar(20), MAX(Autoid))"
    return _one(expr, f"FROM dbo.PU_ArrivalVouchs WHERE ID = {doc} HAVING COUNT(*) = 2")


def rd01_two_lines_sql(rd_id: int) -> str:
    """采购入库单前两行 AutoID：line1|line2。"""
    doc = safe_id(str(rd_id))
    expr = "CONVERT(varchar(20), MIN(AutoID)) + N'|' + CONVERT(varchar(20), MAX(AutoID))"
    return _one(expr, f"FROM dbo.rdrecords01 WHERE ID = {doc} HAVING COUNT(*) = 2")


def arr_line_price_sql(arr_id: int) -> str:
    """到货单首行：含税单价|无税单价|税率|数量。"""
    doc = safe_id(str(arr_id))
    expr = _num("iOriTaxCost", 2) + " + N'|' + " + _num("iOriCost", 2) + " + N'|' + " + _num("iTaxRate", 0) + " + N'|' + " + _num("iQuantity", 2)
    return _one(expr, f"FROM dbo.PU_ArrivalVouchs WHERE ID = {doc} ORDER BY Autoid")


def rd01_line_price_sql(rd_id: int) -> str:
    """采购入库首行：无税单价|含税单价|税率|数量。"""
    doc = safe_id(str(rd_id))
    expr = _num("iUnitCost", 2) + " + N'|' + " + _num("iOriTaxCost", 2) + " + N'|' + " + _num("iTaxRate", 0) + " + N'|' + " + _num("iQuantity", 2)
    return _one(expr, f"FROM dbo.rdrecords01 WHERE ID = {doc} ORDER BY AutoID")


def inv_line_price_sql(pbv_id: int) -> str:
    """采购发票首行：无税单价|含税单价|税率|数量。"""
    doc = safe_id(str(pbv_id))
    expr = _num("iOriCost", 2) + " + N'|' + " + _num("iOriTaxCost", 2) + " + N'|' + " + _num("iTaxRate", 0) + " + N'|' + " + _num("iPBVQuantity", 2)
    return _one(expr, f"FROM dbo.PurBillVouchs WHERE PBVID = {doc} ORDER BY ID")


def po_arr_qty_sql(line_id: int) -> str:
    """采购订单行累计到货数量 iArrQTY。"""
    return _one(_num("iArrQTY", 2), f"FROM dbo.PO_Podetails WHERE ID = {safe_id(str(line_id))}")


def po_arr_all_sql(line_id: int) -> str:
    """采购订单行：iArrQTY|fPoArrQuantity|iArrMoney。"""
    expr = _num("iArrQTY", 2) + " + N'|' + " + _num("fPoArrQuantity", 2) + " + N'|' + " + _num("iArrMoney", 2)
    return _one(expr, f"FROM dbo.PO_Podetails WHERE ID = {safe_id(str(line_id))}")


def po_inv_qty_sql(line_id: int) -> str:
    """采购订单行累计开票数量 iInvQTY。"""
    return _one(_num("iInvQTY", 2), f"FROM dbo.PO_Podetails WHERE ID = {safe_id(str(line_id))}")


def arr_refuse_qty_sql(line_id: int) -> str:
    """到货单行累计拒收数量 fRefuseQuantity。"""
    return _one(_num("fRefuseQuantity", 2), f"FROM dbo.PU_ArrivalVouchs WHERE Autoid = {safe_id(str(line_id))}")


def po_recv_qty_sql(line_id: int) -> str:
    """采购订单行累计入库数量 iReceivedQTY。"""
    return _one(_num("iReceivedQTY", 2), f"FROM dbo.PO_Podetails WHERE ID = {safe_id(str(line_id))}")


def arr_ret_qty_sql(line_id: int) -> str:
    """到货单行累计退货数量 fRetQuantity。"""
    return _one(_num("fRetQuantity", 2), f"FROM dbo.PU_ArrivalVouchs WHERE Autoid = {safe_id(str(line_id))}")


def arr_valid_in_sql(line_id: int) -> str:
    """到货单行累计合格入库数量 fValidInQuan。"""
    return _one(_num("fValidInQuan", 2), f"FROM dbo.PU_ArrivalVouchs WHERE Autoid = {safe_id(str(line_id))}")


def rd01_billed_sql(line_id: int) -> str:
    """采购入库行累计开票数量 iSumBillQuantity。"""
    return _one(_num("iSumBillQuantity", 2), f"FROM dbo.rdrecords01 WHERE AutoID = {safe_id(str(line_id))}")


def purchase_sourced_edit_samples() -> list[tuple[str, str]]:
    return [
        ("pu-src-pick-two", pick_two_invs_sql()),
        ("pu-src-po-two", po_two_lines_sql(100)),
        ("pu-src-arr-two", arr_two_lines_sql(100)),
        ("pu-src-rd01-two", rd01_two_lines_sql(100)),
        ("pu-src-arr-price", arr_line_price_sql(100)),
        ("pu-src-rd01-price", rd01_line_price_sql(100)),
        ("pu-src-inv-price", inv_line_price_sql(100)),
        ("pu-src-po-arr", po_arr_qty_sql(100)),
        ("pu-src-po-arr-all", po_arr_all_sql(100)),
        ("pu-src-po-inv", po_inv_qty_sql(100)),
        ("pu-src-arr-refuse", arr_refuse_qty_sql(100)),
        ("pu-src-po-recv", po_recv_qty_sql(100)),
        ("pu-src-arr-ret", arr_ret_qty_sql(100)),
        ("pu-src-arr-valid", arr_valid_in_sql(100)),
        ("pu-src-rd01-billed", rd01_billed_sql(100)),
    ]
