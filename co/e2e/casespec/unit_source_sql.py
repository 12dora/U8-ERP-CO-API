"""多计量单位来源带出用例（unit_source）的 SQL：挑选只读；唯一的写入是改自建请购单行的件数。"""

from __future__ import annotations

from co.e2e.casespec.stock_plus_sql import safe_lot

_WH = (
    "(SELECT TOP 1 w.cWhCode FROM dbo.Warehouse AS w WHERE ISNULL(w.bWhPos, 0) = 0"
    " AND ISNULL(w.bProxyWh, 0) = 0 ORDER BY w.cWhCode)"
)


def _int(value: object) -> str:
    text = str(value)
    if not text.isascii() or not text.isdigit():
        raise ValueError("单据 id 不是整数")
    return text


def pick_base_sql() -> str:
    """仓库|供应商|部门|采购类型|模板存货（固定换算、可采购可销售、不批次、不保质期、不序列号、免检）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + " + _WH + " + N'|' + v.cVenCode + N'|' + d.cDepCode + N'|' + p.cPTCode + N'|' + i.cInvCode AS v\n"
        "FROM dbo.Inventory AS i\n"
        "CROSS APPLY (SELECT TOP 1 cVenCode FROM dbo.Vendor WHERE ISNULL(cVenExch_name, N'') IN (N'', N'人民币')\n"
        "  AND (dEndDate IS NULL OR dEndDate > GETDATE()) ORDER BY cVenCode) AS v\n"
        "CROSS APPLY (SELECT TOP 1 cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode) AS d\n"
        "CROSS APPLY (SELECT TOP 1 cPTCode FROM dbo.PurchaseType WHERE NULLIF(LTRIM(RTRIM(ISNULL(cRdCode, N''))), N'') IS NOT NULL\n"
        "  ORDER BY ISNULL(bDefault, 0) DESC, cPTCode) AS p\n"
        "WHERE i.iGroupType = 1 AND ISNULL(i.bPurchase, 0) = 1 AND ISNULL(i.bSale, 0) = 1 AND ISNULL(i.bInvBatch, 0) = 0\n"
        "  AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bPropertyCheck, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
        "  AND ISNULL(i.bFree1, 0) = 0 AND ISNULL(i.fInExcess, 0) = 0 AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        "ORDER BY i.cInvCode;"
    )


def pick_sale_sql() -> str:
    """客户|销售类型|部门|业务员|入库类别。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + s.cCusCode + N'|' + s.cSTCode + N'|' + s.cDepCode + N'|' + s.cPersonCode + N'|' + r.cRdCode AS v\n"
        "FROM dbo.SO_SOMain AS s\n"
        "CROSS APPLY (SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE bRdEnd = 1 AND bRdFlag = 1 ORDER BY cRdCode) AS r\n"
        "WHERE s.cVerifier IS NOT NULL AND s.cPersonCode IS NOT NULL AND s.cDepCode IS NOT NULL\n"
        "ORDER BY s.ID DESC;"
    )


def _rows(table: str, key: str, doc: object, columns: tuple[str, str, str]) -> str:
    """columns 是（行主键、辅计量单位、换算率表达式）。每行：行主键|辅计量单位|换算率|件数|数量。"""
    order, unit, rate = columns
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT N'ROW:' + CONVERT(varchar(20), {order}) + N'|' + ISNULL({unit}, N'') + N'|' + {rate}\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 6), ISNULL(iNum, 0)))\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 6), iQuantity)) AS v\n"
        f"FROM dbo.{table} WHERE {key} = {_int(doc)} ORDER BY {order};"
    )


_RATE = "CONVERT(varchar(40), CONVERT(decimal(28, 6), ISNULL(iinvexchrate, 0)))"


def line_sql(kind: str, doc: object) -> str:
    if kind == "purchase_requisition":
        return (
            "SET NOCOUNT ON;\n"
            f"SELECT N'ROW:' + CONVERT(varchar(20), MIN(AutoID)) AS v FROM dbo.PU_AppVouchs WHERE ID = {_int(doc)};"
        )
    if kind == "purchase_order":
        return _rows("PO_Podetails", "POID", doc, ("ID", "cUnitID", "N''"))
    if kind in ("arrival", "purchase_return"):
        return _rows("PU_ArrivalVouchs", "ID", doc, ("Autoid", "cUnitID", _RATE))
    if kind == "sale_order":
        return _rows("SO_SODetails", "ID", doc, ("iSOsID", "cUnitID", _RATE))
    if kind == "dispatch":
        return _rows("DispatchLists", "DLID", doc, ("iDLsID", "cUnitID", _RATE))
    tables = {"product_in": "rdrecords10", "purchase_in": "rdrecords01", "sale_out": "rdrecords32", "other_in": "rdrecords08"}
    return _rows(tables[kind], "ID", doc, ("AutoID", "cAssUnit", _RATE))


def pick_unit_sql(inv: str) -> str:
    """存货组里一个不是库存默认单位、换算率大于 1 的单位：单位|换算率。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + u.cComunitCode + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 6), u.iChangRate)) AS v\n"
        "FROM dbo.Inventory AS i JOIN dbo.ComputationUnit AS u ON u.cGroupCode = i.cGroupCode\n"
        f"WHERE i.cInvCode = N'{safe_lot(inv)}' AND u.iChangRate > 1\n"
        "  AND u.cComunitCode <> ISNULL(i.cSTComUnitCode, i.cComUnitCode)\n"
        "ORDER BY u.iChangRate, u.cComunitCode;"
    )


def pick_qc_item_sql() -> str:
    """要来料检验、可采购的固定换算存货（检验方案沿用不分单位组那一链的）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + i.cInvCode AS v FROM dbo.Inventory AS i\n"
        "WHERE i.bPropertyCheck = 1 AND i.iGroupType = 1 AND ISNULL(i.bPurchase, 0) = 1 AND i.dEDate IS NULL\n"
        "  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
        "  AND ISNULL(i.bFree1, 0) = 0 AND EXISTS (SELECT 1 FROM dbo.bas_part AS p WHERE p.InvCode = i.cInvCode)\n"
        "ORDER BY i.cInvCode;"
    )


def pick_product_check_sql() -> str:
    """检验单位不同于库存默认单位、还能入库的已审核非合并产品检验单：检验单 ID|单位|换算率|仓库|入库类别。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), c.ID) + N'|' + c.CUNITID + N'|'\n"
        "  + CONVERT(varchar(40), CONVERT(decimal(28, 6), c.FCHANGRATE)) + N'|' + " + _WH + " + N'|' + r.cRdCode AS v\n"
        "FROM dbo.QMCHECKVOUCHER AS c JOIN dbo.Inventory AS i ON i.cInvCode = c.CINVCODE\n"
        "JOIN dbo.mom_orderdetail AS d ON d.MoDId = c.SOURCEAUTOID AND d.Status = 3\n"
        "CROSS APPLY (SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE bRdEnd = 1 AND bRdFlag = 1 ORDER BY cRdCode) AS r\n"
        "WHERE c.CVOUCHTYPE = 'QM04' AND c.CVERIFIER IS NOT NULL AND ISNULL(c.BMERGECHECKFLAG, 0) = 0\n"
        "  AND ISNULL(c.BPROINFLAG, 0) = 0 AND i.iGroupType = 1 AND ISNULL(i.bInvBatch, 0) = 0\n"
        "  AND c.CUNITID <> ISNULL(i.cSTComUnitCode, i.cComUnitCode) AND c.FCHANGRATE > 0\n"
        "  AND ISNULL(c.FREGQUANTITY, 0) - ISNULL(c.FsumQuantity, 0) >= 50\n"
        "ORDER BY c.ID DESC;"
    )


def requisition_num_sql(doc: object) -> str:
    """把自建请购单行的件数改成 4（数量 10，换算率 2.5）：接口的请购单行不收件数。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.PU_AppVouchs SET fNum = 4 WHERE ID = {_int(doc)} AND fQuantity = 10;\n"
        "SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;"
    )


def unit_source_samples() -> list[tuple[str, str]]:
    kinds = ("purchase_requisition", "purchase_order", "arrival", "sale_order", "dispatch", "purchase_in", "sale_out", "other_in",
             "product_in")
    return [
        ("unit_source_base", pick_base_sql()),
        ("unit_source_sale", pick_sale_sql()),
        ("unit_source_unit", pick_unit_sql("A")),
        ("unit_source_product_check", pick_product_check_sql()),
        ("unit_source_qc_item", pick_qc_item_sql()),
        ("unit_source_requisition_num", requisition_num_sql(1)),
        *(("unit_source_" + kind, line_sql(kind, 1)) for kind in kinds),
    ]
