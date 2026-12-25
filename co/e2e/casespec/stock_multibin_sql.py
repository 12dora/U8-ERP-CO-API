"""一行多货位用例（stock_multibin）的只读回读 SQL。挑单沿用 stock_positions_edit_sql.two_bins_pick_sql。"""

from __future__ import annotations

from co.e2e.casespec.stock_plus_sql import safe_lot

_DOCS = ("01", "08", "09", "10", "11", "32")


def _doc(vt: str) -> None:
    if vt not in _DOCS:
        raise ValueError(f"不支持的单据短码：{vt}")


def bins_sql(vt: str, doc: int, line: int) -> str:
    """该行的货位记录：每条一行「货位=数量」，按货位排序。"""
    _doc(vt)
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + LTRIM(RTRIM(p.cPosCode)) + N'=' + CONVERT(varchar(40), CONVERT(decimal(20,2), p.iQuantity)) AS v"
        f" FROM dbo.InvPosition AS p WHERE p.cvouchtype = N'{vt}' AND p.RdID = {int(doc)} AND p.RdsID = {int(line)} ORDER BY p.cPosCode;"
    )


def odd_records_sql(vt: str, doc: int, sample: int) -> str:
    """本单的货位记录里，货位和数量以外的列与 sample（U8 按表体单个货位写的单据）的记录不同的条数。"""
    _doc(vt)
    columns = ("cWhCode", "cInvCode", "cBatch", "cSource", "cHandler", "cvouchtype", "cInVouchType", "cvmivencode", "cAssUnit")
    same = " AND ".join(f"ISNULL(s.{name}, N'') = ISNULL(p.{name}, N'')" for name in columns)
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) AS v FROM dbo.InvPosition AS p"
        f" WHERE p.cvouchtype = N'{vt}' AND p.RdID = {int(doc)} AND NOT EXISTS (SELECT 1 FROM dbo.InvPosition AS s"
        f" WHERE s.cvouchtype = N'{vt}' AND s.RdID = {int(sample)} AND {same} AND ISNULL(s.iTrackId, 0) = ISNULL(p.iTrackId, 0)"
        " AND s.bRdFlag = p.bRdFlag AND s.dDate = p.dDate AND s.dVouchDate = p.dVouchDate);"
    )


def drift_sql(wh: str, inv: str) -> str:
    """该仓库、存货下，货位存量与货位记录合计不一致的货位数。"""
    w, i = safe_lot(wh), safe_lot(inv)
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) AS v FROM"
        " (SELECT cPosCode, SUM(iQuantity) AS q FROM dbo.InvPositionSum"
        f" WHERE cWhCode = N'{w}' AND cInvCode = N'{i}' GROUP BY cPosCode) AS s"
        " FULL JOIN (SELECT cPosCode, SUM(CASE WHEN bRdFlag <> 0 THEN iQuantity ELSE -iQuantity END) AS q FROM dbo.InvPosition"
        f" WHERE cWhCode = N'{w}' AND cInvCode = N'{i}' GROUP BY cPosCode) AS p ON p.cPosCode = s.cPosCode"
        " WHERE ABS(ISNULL(s.q, 0) - ISNULL(p.q, 0)) > 0.000001;"
    )


def alloc_inv_sql(alloc: int) -> str:
    """生产订单子件的存货编码。"""
    return f"SET NOCOUNT ON; SELECT N'ROW:' + LTRIM(RTRIM(InvCode)) AS v FROM dbo.mom_moallocate WHERE AllocateId = {int(alloc)};"


def made_inv_sql() -> str:
    """不检验、不批次、不保质期、无计量单位组、允许做生产订单的存货和一个末级部门：存货|部门。"""
    return (
        "SET NOCOUNT ON; SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(i.cInvCode)) + N'|' + LTRIM(RTRIM(d.cDepCode)) AS v FROM dbo.Inventory AS i"
        " CROSS JOIN (SELECT TOP (1) cDepCode FROM dbo.Department WHERE bDepEnd = 1 AND dDepEndDate IS NULL ORDER BY cDepCode) AS d"
        " WHERE ISNULL(i.bFree1, 0) = 0 AND ISNULL(i.bFree2, 0) = 0 AND ISNULL(i.bProductBill, 0) = 1 AND ISNULL(i.bPropertyCheck, 0) = 0"
        " AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0"
        " AND ISNULL(i.bATOModel, 0) = 0 AND ISNULL(i.bInvModel, 0) = 0 AND i.dEDate IS NULL ORDER BY ISNULL(i.bSelf, 0), i.cInvCode;"
    )


def order_line_sql(order: int) -> str:
    """单行生产订单的行主键。"""
    return f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), MAX(MoDId)) AS v FROM dbo.mom_orderdetail WHERE MoId = {int(order)};"


def line_inv_sql(vt: str, doc: int, line: int) -> str:
    """该行货位记录的存货编码（各条相同时一行）。"""
    _doc(vt)
    return (
        "SET NOCOUNT ON; SELECT DISTINCT N'ROW:' + LTRIM(RTRIM(cInvCode)) AS v FROM dbo.InvPosition"
        f" WHERE cvouchtype = N'{vt}' AND RdID = {int(doc)} AND RdsID = {int(line)};"
    )


def stock_multibin_samples() -> list[tuple[str, str]]:
    return [
        ("multibin_bins", bins_sql("08", 1, 1)),
        ("multibin_odd_records", odd_records_sql("08", 1, 2)),
        ("multibin_drift", drift_sql("W01", "I0001")),
        ("multibin_alloc_inv", alloc_inv_sql(1)),
        ("multibin_made_inv", made_inv_sql()),
        ("multibin_order_line", order_line_sql(1)),
        ("multibin_line_inv", line_inv_sql("08", 1, 1)),
    ]
