"""已有行货位修改与台账回读用例（stock_positions_edit）的只读 SQL。"""

from __future__ import annotations

from co.e2e.casespec.stock_plus_sql import safe_lot


def two_bins_pick_sql() -> str:
    """挑一个货位管理仓库、两个末级货位（P_A, P_B）、入库收发类别、出库收发类别、普通存货、供应商。"""
    return """SET NOCOUNT ON;
SELECT TOP (1)
  N'ROW:' + LTRIM(RTRIM(w.cWhCode)) + N'|' + LTRIM(RTRIM(p1.cPosCode)) + N'|' + LTRIM(RTRIM(p2.cPosCode))
  + N'|' + LTRIM(RTRIM(ri.cRdCode)) + N'|' + LTRIM(RTRIM(ro.cRdCode)) + N'|' + LTRIM(RTRIM(i.cInvCode))
  + N'|' + LTRIM(RTRIM(ISNULL(v.cVenCode, N''))) AS v
FROM dbo.Warehouse AS w
CROSS APPLY (SELECT TOP (1) a.cPosCode FROM dbo.Position AS a
             WHERE a.cWhCode = w.cWhCode AND ISNULL(a.bPosEnd, 0) = 1 ORDER BY a.cPosCode) AS p1
CROSS APPLY (SELECT TOP (1) b.cPosCode FROM dbo.Position AS b
             WHERE b.cWhCode = w.cWhCode AND ISNULL(b.bPosEnd, 0) = 1 AND b.cPosCode > p1.cPosCode ORDER BY b.cPosCode) AS p2
CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 1 AND bRdEnd = 1 ORDER BY cRdCode) AS ri
CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 0 AND bRdEnd = 1 ORDER BY cRdCode) AS ro
CROSS JOIN (SELECT TOP (1) cInvCode FROM dbo.Inventory
            WHERE ISNULL(bInvBatch, 0) = 0 AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0
            ORDER BY cInvCode) AS i
OUTER APPLY (SELECT TOP (1) cVenCode FROM dbo.Vendor WHERE dEndDate IS NULL ORDER BY cVenCode) AS v
WHERE ISNULL(w.bWhPos, 0) = 1 AND ISNULL(w.bFreeze, 0) = 0
ORDER BY w.cWhCode;
"""


def invalid_pos_pick_sql(wh: str) -> str:
    """挑非末级货位（同仓）、异仓货位、非货位仓编码。"""
    w = safe_lot(wh)
    return f"""SET NOCOUNT ON;
SELECT N'ROW:'
  + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cPosCode)) FROM dbo.Position WHERE cWhCode = N'{w}' AND ISNULL(bPosEnd, 0) = 0 ORDER BY cPosCode), N'')
  + N'|'
  + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cPosCode)) FROM dbo.Position WHERE cWhCode <> N'{w}' AND ISNULL(bPosEnd, 0) = 1 ORDER BY cPosCode), N'')
  + N'|'
  + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cWhCode)) FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode), N'') AS v;
"""


def multibin_pick_sql() -> str:
    """挑一张未审核且存在多条 InvPosition（同一 RdsID >= 2 行）的库存单据。"""
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(p.cVouchType)) + N'|' + CONVERT(varchar(20), p.RdID) + N'|'
  + CONVERT(varchar(20), p.RdsID) + N'|' + LTRIM(RTRIM(MIN(p.cPosCode))) AS v
FROM dbo.InvPosition AS p
LEFT JOIN dbo.RdRecord08 AS r08 ON p.cVouchType = N'08' AND r08.ID = p.RdID
LEFT JOIN dbo.RdRecord09 AS r09 ON p.cVouchType = N'09' AND r09.ID = p.RdID
LEFT JOIN dbo.RdRecord01 AS r01 ON p.cVouchType = N'01' AND r01.ID = p.RdID
WHERE p.cVouchType IN (N'08', N'09', N'01')
  AND ((p.cVouchType = N'08' AND ISNULL(LTRIM(RTRIM(r08.cHandler)), N'') = N'')
    OR (p.cVouchType = N'09' AND ISNULL(LTRIM(RTRIM(r09.cHandler)), N'') = N'')
    OR (p.cVouchType = N'01' AND ISNULL(LTRIM(RTRIM(r01.cHandler)), N'') = N''))
GROUP BY p.cVouchType, p.RdID, p.RdsID
HAVING COUNT(*) > 1
ORDER BY p.RdID DESC;
"""


def sale_out_pick_sql() -> str:
    """账套是否不收无来源销售出库单（启用销售管理或 ST.bSAcreat），并挑一个在用客户与末级部门（供改货位验证）。"""
    return """SET NOCOUNT ON;
SELECT N'ROW:'
  + CASE WHEN EXISTS (SELECT 1 FROM dbo.AccInformation WHERE (cSysID = N'SA' AND cName = N'dSaleStartDate' AND ISNULL(LTRIM(RTRIM(cValue)), N'') <> N'')
                     OR (cSysID = N'ST' AND cName = N'bSAcreat' AND LTRIM(RTRIM(cValue)) IN (N'True', N'1')))
         THEN N'1' ELSE N'0' END
  + N'|' + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cCusCode)) FROM dbo.Customer WHERE dEndDate IS NULL ORDER BY cCusCode), N'')
  + N'|' + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cDepCode)) FROM dbo.Department WHERE ISNULL(bDepEnd, 1) = 1 ORDER BY cDepCode), N'') AS v;
"""


_BODY_TABLES = {
    "01": "rdrecords01",
    "08": "rdrecords08",
    "09": "rdrecords09",
    "10": "rdrecords10",
    "11": "rdrecords11",
    "32": "rdrecords32",
    "34": "rdrecords34",
}


def pos_line_ids_sql(vt: str, doc_id: int) -> str:
    table = _BODY_TABLES.get(vt)
    if table is None:
        raise ValueError(f"不支持的单据短码：{vt}")
    return (
        f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), AutoID) AS v"
        f" FROM dbo.{table} WHERE ID = {int(doc_id)} ORDER BY AutoID;"
    )


def line_pos_sql(vt: str, doc_id: int, rds_id: int) -> str:
    v = safe_lot(vt)
    return (
        f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) + N'|'"
        f" + ISNULL(MAX(LTRIM(RTRIM(cPosCode))), N'') AS v"
        f" FROM dbo.InvPosition WHERE cVouchType = N'{v}' AND RdID = {int(doc_id)} AND RdsID = {int(rds_id)};"
    )


def doc_pos_count_sql(vt: str, doc_id: int) -> str:
    v = safe_lot(vt)
    return (
        f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) + N'|'"
        f" + CONVERT(varchar(40), ISNULL(SUM(iQuantity), 0)) AS v"
        f" FROM dbo.InvPosition WHERE cVouchType = N'{v}' AND RdID = {int(doc_id)};"
    )


def row_pos_col_sql(table: str, rds_id: int) -> str:
    return (
        f"SET NOCOUNT ON; SELECT N'ROW:' + ISNULL(LTRIM(RTRIM(cPosition)), N'') AS v"
        f" FROM dbo.{table} WHERE AutoID = {int(rds_id)};"
    )


def stock_pos_edit_samples() -> list[tuple[str, str]]:
    return [
        ("pos_edit_two_bins", two_bins_pick_sql()),
        ("pos_edit_invalid_pick", invalid_pos_pick_sql("01")),
        ("pos_edit_multibin_pick", multibin_pick_sql()),
        ("pos_edit_sale_out_pick", sale_out_pick_sql()),
        ("pos_edit_line_ids", pos_line_ids_sql("34", 1)),
        ("pos_edit_line_pos", line_pos_sql("08", 1, 1)),
        ("pos_edit_doc_count", doc_pos_count_sql("08", 1)),
        ("pos_edit_row_col", row_pos_col_sql("rdrecords08", 1)),
    ]
