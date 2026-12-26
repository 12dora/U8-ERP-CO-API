"""库存自由修改、红字采购入库修改、换存货、产成品入库修改及来源库存销售出库换仓（stock_free_edit）的 SQL。

返回 ROW:a|b|…，id 只接受正整数（safe_id）。
"""

from __future__ import annotations

from co.e2e.account_values import HOME_SQL
from co.e2e.casespec.stock_misc_sql import safe_id


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(expr: str, scale: int = 2) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,{scale}), ISNULL({expr}, 0)))"


def stock_free_pick_sql() -> str:
    """挑非货位仓、2 个有结存(>=5)的普通外购存货、供应商、部门、采购类型、领料出库类：wh|ven|dep|pt|rd_out|inv1|inv2|mat_opt。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH cand AS (\n"
        "  SELECT c.cWhCode, c.cInvCode, SUM(ISNULL(c.iQuantity,0)-ISNULL(c.fOutQuantity,0)-ISNULL(c.fStopQuantity,0)) AS avail\n"
        "  FROM dbo.CurrentStock AS c\n"
        "  JOIN dbo.Warehouse AS w ON w.cWhCode = c.cWhCode AND ISNULL(w.bWhPos, 0) = 0\n"
        "  JOIN dbo.Inventory AS i ON i.cInvCode = c.cInvCode AND ISNULL(i.bPurchase, 0) = 1\n"
        "    AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bPropertyCheck, 0) = 0\n"
        "    AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        "  WHERE ISNULL(c.cBatch, N'') = N'' AND ISNULL(c.cFree1, N'') = N'' AND ISNULL(c.cFree2, N'') = N''\n"
        "  GROUP BY c.cWhCode, c.cInvCode\n"
        "  HAVING SUM(ISNULL(c.iQuantity,0)-ISNULL(c.fOutQuantity,0)-ISNULL(c.fStopQuantity,0)) >= 5\n"
        "), ranked AS (\n"
        "  SELECT cWhCode, cInvCode, ROW_NUMBER() OVER (PARTITION BY cWhCode ORDER BY cInvCode) AS rn FROM cand\n"
        "), pair AS (\n"
        "  SELECT TOP 1 a.cWhCode, a.cInvCode AS inv1, b.cInvCode AS inv2\n"
        "  FROM ranked AS a JOIN ranked AS b ON b.cWhCode = a.cWhCode AND a.rn = 1 AND b.rn = 2\n"
        "  ORDER BY a.cWhCode\n"
        "), ven AS (\n"
        "  SELECT TOP 1 cVenCode FROM dbo.Vendor\n"
        "  WHERE ISNULL(cVenExch_name, N'') IN (N'', " + HOME_SQL + ") AND (dEndDate IS NULL OR dEndDate > GETDATE())\n"
        "  ORDER BY cVenCode\n"
        "), dep AS (\n"
        "  SELECT TOP 1 cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode\n"
        "), pt AS (\n"
        "  SELECT TOP 1 cPTCode FROM dbo.PurchaseType\n"
        "  WHERE NULLIF(LTRIM(RTRIM(ISNULL(cRdCode, N''))), N'') IS NOT NULL\n"
        "  ORDER BY ISNULL(bDefault, 0) DESC, cPTCode\n"
        "), rd AS (\n"
        "  SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE ISNULL(bRdFlag, 0) = 0 AND ISNULL(bRdEnd, 0) = 1 ORDER BY cRdCode\n"
        "), opt AS (\n"
        "  SELECT TOP 1 ISNULL(cValue, N'False') AS v FROM dbo.AccInformation WHERE cSysID = N'ST' AND cName = N'ballowAddnewVouch'\n"
        ")\n"
        "SELECT TOP 1 N'ROW:' + p.cWhCode + N'|' + ven.cVenCode + N'|' + dep.cDepCode + N'|' + pt.cPTCode\n"
        "  + N'|' + rd.cRdCode + N'|' + p.inv1 + N'|' + p.inv2 + N'|' + ISNULL((SELECT v FROM opt), N'False') AS v\n"
        "FROM pair AS p CROSS JOIN ven CROSS JOIN dep CROSS JOIN pt CROSS JOIN rd;\n"
    )


def rd11_state_sql(doc_id: int) -> str:
    """材料出库单：行数|首行存货|首行数量|表头备注。"""
    doc = safe_id(str(doc_id))
    expr = (
        "CONVERT(varchar(10), (SELECT COUNT(*) FROM dbo.rdrecords11 WHERE ID = h.ID)) + N'|' + "
        "b.cInvCode + N'|' + " + _num("b.iQuantity") + " + N'|' + ISNULL(h.cMemo, N'')"
    )
    frm = f"FROM dbo.RdRecord11 AS h JOIN dbo.rdrecords11 AS b ON b.ID = h.ID WHERE h.ID = {doc} ORDER BY b.AutoID"
    return _one(expr, frm)


def rd01_red_state_sql(doc_id: int) -> str:
    """红字采购入库单：bredvouch|行数|首行存货|首行数量|首行含税单价|表头备注。"""
    doc = safe_id(str(doc_id))
    expr = (
        "CONVERT(varchar(5), ISNULL(h.bredvouch, 0)) + N'|' + "
        "CONVERT(varchar(10), (SELECT COUNT(*) FROM dbo.rdrecords01 WHERE ID = h.ID)) + N'|' + "
        "b.cInvCode + N'|' + " + _num("b.iQuantity") + " + N'|' + " + _num("b.iOriTaxCost")
        + " + N'|' + ISNULL(h.cMemo, N'')"
    )
    frm = f"FROM dbo.RdRecord01 AS h JOIN dbo.rdrecords01 AS b ON b.ID = h.ID WHERE h.ID = {doc} ORDER BY b.AutoID"
    return _one(expr, frm)


def rd08_state_sql(doc_id: int) -> str:
    """其他入库单首行：AutoID|存货|数量。"""
    doc = safe_id(str(doc_id))
    expr = "CONVERT(varchar(20), AutoID) + N'|' + cInvCode + N'|' + " + _num("iQuantity")
    return _one(expr, f"FROM dbo.rdrecords08 WHERE ID = {doc} ORDER BY AutoID")


def first_line_sql(table: str, doc_id: int) -> str:
    if table not in ("rdrecords01", "rdrecords08", "rdrecords10", "rdrecords11", "AdjustPVouchs"):
        raise ValueError("不支持的表名")
    col = "autoID" if table == "AdjustPVouchs" else "AutoID"
    return _one(f"CONVERT(varchar(20), MIN({col}))", f"FROM dbo.{table} WHERE ID = {safe_id(str(doc_id))}")


def binned_pick_sql() -> str:
    """挑 1 个货位仓、2 个末级货位及普通存货（货位行换料 409 与 19 货位调整换料 400）：wh|pos1|pos2|inv1|inv2。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH pos AS (\n"
        "  SELECT w.cWhCode, p.cPosCode, ROW_NUMBER() OVER (PARTITION BY w.cWhCode ORDER BY p.cPosCode) AS rn\n"
        "  FROM dbo.Warehouse AS w JOIN dbo.Position AS p ON p.cWhCode = w.cWhCode\n"
        "  WHERE ISNULL(w.bWhPos, 0) = 1 AND ISNULL(w.bFreeze, 0) = 0 AND ISNULL(p.bPosEnd, 0) = 1\n"
        "), whp AS (\n"
        "  SELECT TOP 1 a.cWhCode, a.cPosCode AS p1, b.cPosCode AS p2\n"
        "  FROM pos AS a JOIN pos AS b ON b.cWhCode = a.cWhCode AND a.rn = 1 AND b.rn = 2 ORDER BY a.cWhCode\n"
        "), invs AS (\n"
        "  SELECT TOP 2 i.cInvCode, ROW_NUMBER() OVER (ORDER BY i.cInvCode) AS rn\n"
        "  FROM dbo.Inventory AS i WHERE ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0\n"
        "    AND ISNULL(i.bSerial, 0) = 0 AND ISNULL(i.bService, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0\n"
        "    AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        ")\n"
        "SELECT TOP 1 N'ROW:' + whp.cWhCode + N'|' + whp.p1 + N'|' + whp.p2 + N'|' + i1.cInvCode + N'|' + i2.cInvCode AS v\n"
        "FROM whp JOIN invs AS i1 ON i1.rn = 1 JOIN invs AS i2 ON i2.rn = 2;\n"
    )


def pos_stock_pick_sql() -> str:
    """挑 1 条有货位结存 >= 2 的普通存货与同仓另一末级货位（新建货位调整单 19 测换料 400）：wh|pos1|pos2|inv1|inv2。"""
    other_pos = "FROM dbo.Position AS p WHERE p.cWhCode = s.cWhCode AND p.cPosCode <> s.cPosCode AND ISNULL(p.bPosEnd, 0) = 1"
    other_inv = (
        "FROM dbo.Inventory AS x WHERE x.cInvCode <> s.cInvCode\n"
        "    AND ISNULL(x.bInvBatch, 0) = 0 AND ISNULL(x.bInvQuality, 0) = 0 AND ISNULL(x.bSerial, 0) = 0\n"
        "    AND ISNULL(x.bService, 0) = 0 AND (x.dEDate IS NULL OR x.dEDate > GETDATE())"
    )
    # 先定下那一行结存，另一货位、另一存货只对这一行取（不对每一行结存各取一次再排序）。
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + s.cWhCode + N'|' + s.cPosCode + N'|' + p2.cPosCode + N'|' + s.cInvCode + N'|' + i2.cInvCode AS v\n"
        "FROM (\n"
        "  SELECT TOP (1) s.cWhCode, s.cPosCode, s.cInvCode FROM dbo.InvPositionSum AS s\n"
        "  JOIN dbo.Warehouse AS w ON w.cWhCode = s.cWhCode AND ISNULL(w.bWhPos, 0) = 1 AND ISNULL(w.bFreeze, 0) = 0\n"
        "  JOIN dbo.Inventory AS i ON i.cInvCode = s.cInvCode AND ISNULL(i.bInvBatch, 0) = 0\n"
        "    AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0\n"
        "    AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        "  WHERE ISNULL(s.cBatch, N'') = N'' AND ISNULL(s.iQuantity, 0) >= 2 AND ISNULL(s.cFree1, N'') = N''\n"
        "    AND ISNULL(s.iTrackId, 0) = 0\n"
        f"    AND EXISTS (SELECT 1 {other_pos})\n"
        f"    AND EXISTS (SELECT 1 {other_inv})\n"
        "  ORDER BY s.cWhCode, s.cPosCode, s.cInvCode\n"
        ") AS s\n"
        f"CROSS APPLY (SELECT TOP (1) p.cPosCode {other_pos} ORDER BY p.cPosCode) AS p2\n"
        f"CROSS APPLY (SELECT TOP (1) x.cInvCode {other_inv} ORDER BY x.cInvCode) AS i2;\n"
    )


def nosrc_mat_pick_sql() -> str:
    """挑 1 张未审核的无来源材料出库单（ST.ballowAddnewVouch 打开时测 409 用）：id|line_id。"""
    expr = "CONVERT(varchar(20), h.ID) + N'|' + CONVERT(varchar(20), MIN(b.AutoID))"
    frm = (
        "FROM dbo.RdRecord11 AS h JOIN dbo.rdrecords11 AS b ON b.ID = h.ID\n"
        "WHERE ISNULL(h.cSource, N'') = N'库存' AND LTRIM(RTRIM(ISNULL(h.cHandler, N''))) = N''\n"
        "  AND ISNULL(h.bredvouch, 0) = 0\n"
        "GROUP BY h.ID ORDER BY h.ID DESC"
    )
    return _one(expr, frm)


def mo_nonqc_pick_sql() -> str:
    """挑自制免检母件、子件、订单类型、部门、非货位仓、入库类与 bOverMPIn：inv|sub|excess|motype|dep|wh|rd_in|over_mp。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH inv AS (\n"
        "  SELECT TOP 1 i.cInvCode, ISNULL(i.fInExcess, 0) AS ex FROM dbo.Inventory AS i\n"
        "  WHERE ISNULL(i.bSelf, 0) = 1 AND ISNULL(i.bBomMain, 0) = 1 AND ISNULL(i.bPropertyCheck, 0) = 0\n"
        "    AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
        "    AND ISNULL(i.iGroupType, 0) = 0 AND ISNULL(i.fInExcess, 0) <= 1 AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        "    AND NOT EXISTS (SELECT 1 FROM dbo.bas_part AS bp JOIN dbo.bom_parent AS p ON p.ParentId = bp.PartId\n"
        "                    WHERE bp.InvCode = i.cInvCode)\n"
        "  ORDER BY i.cInvCode\n"
        "), sub AS (\n"
        "  SELECT TOP 1 i.cInvCode FROM dbo.Inventory AS i WHERE ISNULL(i.bBomSub, 0) = 1\n"
        "    AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
        "    AND ISNULL(i.iGroupType, 0) = 0 AND (i.dEDate IS NULL OR i.dEDate > GETDATE()) ORDER BY i.cInvCode\n"
        "), mt AS (SELECT TOP 1 LTRIM(RTRIM(MoTypeCode)) AS code FROM dbo.mom_motype ORDER BY MoTypeCode),\n"
        "dep AS (SELECT TOP 1 cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode),\n"
        "wh AS (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode),\n"
        "rd AS (SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE ISNULL(bRdFlag, 0) = 1 AND ISNULL(bRdEnd, 0) = 1 ORDER BY cRdCode),\n"
        "opt AS (SELECT TOP 1 ISNULL(cValue, N'False') AS v FROM dbo.AccInformation WHERE cSysID = N'ST' AND cName = N'bOverMPIn')\n"
        "SELECT TOP 1 N'ROW:' + inv.cInvCode + N'|' + sub.cInvCode + N'|' + " + _num("inv.ex", 4) + " + N'|' + mt.code\n"
        "  + N'|' + dep.cDepCode + N'|' + wh.cWhCode + N'|' + rd.cRdCode + N'|' + ISNULL((SELECT v FROM opt), N'False') AS v\n"
        "FROM inv CROSS JOIN sub CROSS JOIN mt CROSS JOIN dep CROSS JOIN wh CROSS JOIN rd;\n"
    )


def mo_detail_sql(moid: int) -> str:
    """生产订单首行：MoDId|QualifiedInQty。"""
    doc = safe_id(str(moid))
    expr = "CONVERT(varchar(20), MoDId) + N'|' + " + _num("QualifiedInQty")
    return _one(expr, f"FROM dbo.mom_orderdetail WHERE MoId = {doc} ORDER BY MoDId")


def rej_pin_pick_sql() -> str:
    """挑 1 张未审核、未记账、订单行仍审核的来源产品不良品处理单的产成品入库单（测禁改数量 400）：id|line_id|qty。"""
    expr = "CONVERT(varchar(20), h.ID) + N'|' + CONVERT(varchar(20), b.AutoID) + N'|' + " + _num("b.iQuantity")
    frm = (
        "FROM dbo.RdRecord10 AS h JOIN dbo.rdrecords10 AS b ON b.ID = h.ID\n"
        "JOIN dbo.mom_orderdetail AS d ON d.MoDId = b.iMPoIds\n"
        "WHERE h.cSource = N'产品不良品处理单' AND LTRIM(RTRIM(ISNULL(h.cHandler, N''))) = N''\n"
        "  AND LTRIM(RTRIM(ISNULL(h.cAccounter, N''))) = N'' AND LTRIM(RTRIM(ISNULL(b.cbaccounter, N''))) = N''\n"
        "  AND d.Status = 3\n"
        "ORDER BY h.ID DESC, b.AutoID"
    )
    return _one(expr, frm)


def stock_avail_sql(wh: str, inv: str) -> str:
    """某仓库某存货不分批可用量。"""
    return _one(
        _num("SUM(ISNULL(iQuantity,0)-ISNULL(fOutQuantity,0)-ISNULL(fStopQuantity,0))"),
        f"FROM dbo.CurrentStock WHERE cWhCode = N'{wh}' AND cInvCode = N'{inv}' AND ISNULL(cBatch, N'') = N''",
    )


def qm04_plain_pick_sql() -> str:
    """挑 1 张已审核、非合并、剩余 >= 4 的 QM04 产品检验单及非货位仓与入库类：check_id|modid|cap|wh|rd_in。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH wh AS (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode),\n"
        "rd AS (SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE ISNULL(bRdFlag, 0) = 1 AND ISNULL(bRdEnd, 0) = 1 ORDER BY cRdCode)\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), q.ID) + N'|' + CONVERT(varchar(20), d.MoDId)\n"
        "  + N'|' + " + _num("ISNULL(q.FREGQUANTITY,0)+ISNULL(q.FCONQUANTIY,0)-ISNULL(q.FsumQuantity,0)")
        + " + N'|' + wh.cWhCode + N'|' + rd.cRdCode AS v\n"
        "FROM dbo.QMCHECKVOUCHER AS q\n"
        "JOIN dbo.mom_orderdetail AS d ON d.MoDId = q.SOURCEAUTOID\n"
        "JOIN dbo.Inventory AS i ON i.cInvCode = q.CINVCODE\n"
        "CROSS JOIN wh CROSS JOIN rd\n"
        "WHERE q.CVOUCHTYPE = N'QM04' AND ISNULL(q.BMERGECHECKFLAG, 0) = 0 AND ISNULL(q.CVERIFIER, N'') <> N''\n"
        "  AND q.CSOURCE = N'生产订单' AND ISNULL(q.BPROINFLAG, 0) = 0 AND d.Status = 3\n"
        "  AND ISNULL(q.FREGQUANTITY,0)+ISNULL(q.FCONQUANTIY,0)-ISNULL(q.FsumQuantity,0) >= 4\n"
        "  AND ISNULL(d.Qty,0)-ISNULL(d.QualifiedInQty,0) > 4\n"
        "  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
        "ORDER BY q.ID DESC;\n"
    )


def qm04_levels_sql(check_id: int, modid: int) -> str:
    """非合并检验单累计入库|生产订单行合格入库。"""
    cid = safe_id(str(check_id))
    mid = safe_id(str(modid))
    expr = (
        _num(f"(SELECT MAX(FsumQuantity) FROM dbo.QMCHECKVOUCHER WHERE ID = {cid})")
        + " + N'|' + "
        + _num(f"(SELECT MAX(QualifiedInQty) FROM dbo.mom_orderdetail WHERE MoDId = {mid})")
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v;\n"


def qm04_merged_pick_sql() -> str:
    """挑 1 张已审核、合并检验且来源剩余 >= 4 的 QM04：check_id|autoid|modid|cap|wh|rd_in。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH wh AS (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode),\n"
        "rd AS (SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE ISNULL(bRdFlag, 0) = 1 AND ISNULL(bRdEnd, 0) = 1 ORDER BY cRdCode)\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), q.ID) + N'|' + CONVERT(varchar(20), m.AUTOID)\n"
        "  + N'|' + CONVERT(varchar(20), d.MoDId) + N'|' + "
        + _num("ISNULL(m.FREGQUANTITY,0)+ISNULL(m.FCONQUANTIY,0)-ISNULL(m.FSUMQUANTITY,0)")
        + " + N'|' + wh.cWhCode + N'|' + rd.cRdCode AS v\n"
        "FROM dbo.QMCHECKVOUCHER AS q\n"
        "JOIN dbo.QMMergeCheckDetail AS m ON m.ID = q.ID\n"
        "JOIN dbo.mom_orderdetail AS d ON d.MoDId = m.SOURCEAUTOID\n"
        "JOIN dbo.Inventory AS i ON i.cInvCode = q.CINVCODE\n"
        "CROSS JOIN wh CROSS JOIN rd\n"
        "WHERE q.CVOUCHTYPE = N'QM04' AND ISNULL(q.BMERGECHECKFLAG, 0) = 1 AND ISNULL(q.CVERIFIER, N'') <> N''\n"
        "  AND q.CSOURCE = N'生产订单' AND ISNULL(q.BPROINFLAG, 0) = 0 AND ISNULL(m.BPROINFLAG, 0) = 0\n"
        "  AND d.Status = 3 AND d.InvCode = q.CINVCODE\n"
        "  AND ISNULL(m.FREGQUANTITY,0)+ISNULL(m.FCONQUANTIY,0)-ISNULL(m.FSUMQUANTITY,0) >= 4\n"
        "  AND ISNULL(d.Qty,0)-ISNULL(d.QualifiedInQty,0) > 4\n"
        "  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
        "ORDER BY q.ID DESC, m.AUTOID;\n"
    )


_ALLOWED_OPTS = {
    ("SA", "dSaleStartDate"),
    ("ST", "bSAcreat"),
    ("ST", "bCanModifySaleoutWh"),
    ("ST", "bOverDispOut"),
    ("ST", "bSaleOutCheck"),
}


def acc_opt_set_sql(sys_id: str, name: str, value: str) -> str:
    """翻转白名单内的 AccInformation 选项（配合 with_restore 还原）。"""
    if (sys_id, name) not in _ALLOWED_OPTS:
        raise ValueError(f"不允许翻转选项 {sys_id}.{name}")
    safe_val = value.replace("'", "''")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.AccInformation SET cValue = N'{safe_val}' WHERE cSysID = N'{sys_id}' AND cName = N'{name}';\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), @@ROWCOUNT) AS v;\n"
    )


def stock_free_edit_samples() -> list[tuple[str, str]]:
    return [
        ("stock-free-pick", stock_free_pick_sql()),
        ("stock-free-rd11", rd11_state_sql(100)),
        ("stock-free-rd01-red", rd01_red_state_sql(100)),
        ("stock-free-rd08", rd08_state_sql(100)),
        ("stock-free-first-10", first_line_sql("rdrecords10", 100)),
        ("stock-free-binned", binned_pick_sql()),
        ("stock-free-pos-stock", pos_stock_pick_sql()),
        ("stock-free-nosrc-mat", nosrc_mat_pick_sql()),
        ("stock-free-over-receipt", over_receipt_sql()),
        ("stock-free-mo-nonqc", mo_nonqc_pick_sql()),
        ("stock-free-mo-det", mo_detail_sql(100)),
        ("stock-free-rej-pin", rej_pin_pick_sql()),
        ("stock-free-avail", stock_avail_sql("W01", "I0001")),
        ("stock-free-qm04-plain", qm04_plain_pick_sql()),
        ("stock-free-qm04-levels", qm04_levels_sql(100, 200)),
        ("stock-free-qm04-merged", qm04_merged_pick_sql()),
    ]


def over_receipt_sql() -> str:
    """库存选项 ST.bOverMPIn（允许超生产订单入库）：1 打开，0 关闭。"""
    return """SET NOCOUNT ON;
SELECT N'ROW:' + CASE WHEN EXISTS (SELECT 1 FROM dbo.AccInformation
  WHERE cSysID = N'ST' AND cName = N'bOverMPIn' AND LOWER(cValue) IN (N'1', N'true')) THEN N'1' ELSE N'0' END AS v;
"""
