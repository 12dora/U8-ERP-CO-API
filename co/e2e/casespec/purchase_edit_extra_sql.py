"""采购扩展修改补充用例（purchase_edit_extra）的挑单与回读 SQL。

覆盖：超订单比例上限（PU.bOverPO + fInExcess）、红字采购发票新增行（op=add）、
来料检验单来源采购入库加量（QM03）以及外币请购单仅改备注。
返回 ROW:a|b|…，id 只接受正整数（safe_id）。
"""

from __future__ import annotations

from co.e2e.account_values import HOME_SQL, literal
from co.e2e.casespec.stock_misc_sql import safe_id


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(expr: str, scale: int = 2) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,{scale}), ISNULL({expr}, 0)))"


_HAS_EXCESS = "ISNULL(i.fInExcess, 0) > 0 AND ISNULL(i.fInExcess, 0) <= 1"
_OVER_PO = "cSysID = N'PU' AND cName = N'bOverPO'"


def over_po_set_sql(new: str, old: str) -> str:
    """把超订单到货选项从 old 改成 new（只改值等于 old 的那一行）；一行：<改动行数>。"""
    for value in (new, old):
        if not value.isalnum():
            raise ValueError(f"选项值不正确：{value!r}")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.AccInformation SET cValue = N'{new}' WHERE {_OVER_PO} AND cValue = N'{old}';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def arrival_last_line_sql(doc: int) -> str:
    """到货单最后加的行 Autoid。"""
    return _one("CONVERT(varchar(20), MAX(Autoid))", f"FROM dbo.PU_ArrivalVouchs WHERE ID = {safe_id(str(doc))}")


def pick_excess_sql(excess: str = _HAS_EXCESS) -> str:
    """挑 1 个超额上限符合 excess 的外购不批次存货及 PU.bOverPO：inv|excess|boverpo|wh|ven|dep|pt。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH inv AS (\n"
        "  SELECT TOP 1 i.cInvCode, i.fInExcess FROM dbo.Inventory AS i\n"
        "  WHERE ISNULL(i.bPurchase, 0) = 1 AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0\n"
        "    AND ISNULL(i.iGroupType, 0) = 0 AND " + excess + "\n"
        "    AND (i.dEDate IS NULL OR i.dEDate > GETDATE()) ORDER BY i.cInvCode\n"
        "), opt AS (\n"
        "  SELECT TOP 1 ISNULL(cValue, N'False') AS v FROM dbo.AccInformation WHERE cSysID = N'PU' AND cName = N'bOverPO'\n"
        "), wh AS (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode),\n"
        "ven AS (SELECT TOP 1 cVenCode FROM dbo.Vendor WHERE ISNULL(cVenExch_name, N'') IN (N'', " + HOME_SQL + ")\n"
        "        AND (dEndDate IS NULL OR dEndDate > GETDATE()) ORDER BY cVenCode),\n"
        "dep AS (SELECT TOP 1 cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode),\n"
        "pt AS (SELECT TOP 1 cPTCode FROM dbo.PurchaseType WHERE NULLIF(LTRIM(RTRIM(ISNULL(cRdCode, N''))), N'') IS NOT NULL\n"
        "       ORDER BY ISNULL(bDefault, 0) DESC, cPTCode)\n"
        "SELECT TOP 1 N'ROW:' + inv.cInvCode + N'|' + " + _num("inv.fInExcess", 4)
        + " + N'|' + ISNULL((SELECT v FROM opt), N'False') + N'|' + wh.cWhCode + N'|' + ven.cVenCode\n"
        "  + N'|' + dep.cDepCode + N'|' + pt.cPTCode AS v\n"
        "FROM inv CROSS JOIN wh CROSS JOIN ven CROSS JOIN dep CROSS JOIN pt;\n"
    )


def pick_stock_two_sql() -> str:
    """挑同一非货位仓内可用量 >= 5 的 2 个普通外购存货（红字入库 + 红字发票新增行用）：wh|ven|dep|pt|inv1|inv2。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH cand AS (\n"
        "  SELECT c.cWhCode, c.cInvCode\n"
        "  FROM dbo.CurrentStock AS c\n"
        "  JOIN dbo.Warehouse AS w ON w.cWhCode = c.cWhCode AND ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0\n"
        "  JOIN dbo.Inventory AS i ON i.cInvCode = c.cInvCode AND ISNULL(i.bPurchase, 0) = 1\n"
        "    AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bPropertyCheck, 0) = 0\n"
        "    AND (i.dEDate IS NULL OR i.dEDate > GETDATE())\n"
        "  WHERE ISNULL(c.cBatch, N'') = N'' AND ISNULL(c.cFree1, N'') = N'' AND ISNULL(c.cFree2, N'') = N''\n"
        "  GROUP BY c.cWhCode, c.cInvCode\n"
        "  HAVING SUM(ISNULL(c.iQuantity,0)-ISNULL(c.fOutQuantity,0)-ISNULL(c.fStopQuantity,0)) >= 5\n"
        "), ranked AS (SELECT cWhCode, cInvCode, ROW_NUMBER() OVER (PARTITION BY cWhCode ORDER BY cInvCode) AS rn FROM cand),\n"
        "pair AS (SELECT TOP 1 a.cWhCode, a.cInvCode AS inv1, b.cInvCode AS inv2\n"
        "         FROM ranked AS a JOIN ranked AS b ON b.cWhCode = a.cWhCode AND a.rn = 1 AND b.rn = 2 ORDER BY a.cWhCode),\n"
        "ven AS (SELECT TOP 1 cVenCode FROM dbo.Vendor WHERE ISNULL(cVenExch_name, N'') IN (N'', " + HOME_SQL + ")\n"
        "        AND (dEndDate IS NULL OR dEndDate > GETDATE()) ORDER BY cVenCode),\n"
        "dep AS (SELECT TOP 1 cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode),\n"
        "pt AS (SELECT TOP 1 cPTCode FROM dbo.PurchaseType WHERE NULLIF(LTRIM(RTRIM(ISNULL(cRdCode, N''))), N'') IS NOT NULL\n"
        "       ORDER BY ISNULL(bDefault, 0) DESC, cPTCode)\n"
        "SELECT TOP 1 N'ROW:' + p.cWhCode + N'|' + ven.cVenCode + N'|' + dep.cDepCode + N'|' + pt.cPTCode\n"
        "  + N'|' + p.inv1 + N'|' + p.inv2 AS v\n"
        "FROM pair AS p CROSS JOIN ven CROSS JOIN dep CROSS JOIN pt;\n"
    )


def qm03_pick_sql() -> str:
    """挑 1 张已审核、非合并、剩余 >= 4 的 QM03 来料检验单：check_id|arr_line|po_line|cap|wh。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH wh AS (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode)\n"
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), q.ID) + N'|' + CONVERT(varchar(20), s.Autoid)\n"
        "  + N'|' + CONVERT(varchar(20), d.ID) + N'|' + "
        + _num("ISNULL(q.FREGQUANTITY,0)+ISNULL(q.FCONQUANTIY,0)-ISNULL(q.FsumQuantity,0)")
        + " + N'|' + wh.cWhCode AS v\n"
        "FROM dbo.QMCHECKVOUCHER AS q\n"
        "JOIN dbo.PU_ArrivalVouchs AS s ON s.Autoid = q.SOURCEAUTOID\n"
        "JOIN dbo.PO_Podetails AS d ON d.ID = s.iPOsID\n"
        "JOIN dbo.Inventory AS i ON i.cInvCode = q.CINVCODE\n"
        "CROSS JOIN wh\n"
        "WHERE q.CVOUCHTYPE = N'QM03' AND q.CSOURCE = N'到货单' AND ISNULL(q.BMERGECHECKFLAG, 0) = 0\n"
        "  AND LTRIM(RTRIM(ISNULL(q.CVERIFIER, N''))) <> N'' AND LTRIM(RTRIM(ISNULL(s.cbCloser, N''))) = N''\n"
        "  AND ISNULL(q.FREGQUANTITY,0)+ISNULL(q.FCONQUANTIY,0)-ISNULL(q.FsumQuantity,0) >= 4\n"
        "  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0\n"
        "ORDER BY q.ID DESC;\n"
    )


def qm03_levels_sql(check_id: int, arr_line: int, po_line: int) -> str:
    """QM03 累计入库|到货行 fValidInQuan|订单行 freceivedqty。"""
    cid, aid, pid = safe_id(str(check_id)), safe_id(str(arr_line)), safe_id(str(po_line))
    expr = (
        _num(f"(SELECT MAX(FsumQuantity) FROM dbo.QMCHECKVOUCHER WHERE ID = {cid})")
        + " + N'|' + " + _num(f"(SELECT MAX(fValidInQuan) FROM dbo.PU_ArrivalVouchs WHERE Autoid = {aid})")
        + " + N'|' + " + _num(f"(SELECT MAX(freceivedqty) FROM dbo.PO_Podetails WHERE ID = {pid})")
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v;\n"


def fx_req_seed_sql(fx: str) -> str:
    """挑自建外币请购单所需主数据：dep|inv1|inv2|exch。"""
    return (
        "SET NOCOUNT ON;\n"
        "WITH invs AS (\n"
        "  SELECT TOP 2 cInvCode, ROW_NUMBER() OVER (ORDER BY cInvCode) AS rn\n"
        "  FROM dbo.Inventory WHERE ISNULL(bPurchase, 0) = 1 AND ISNULL(bInvBatch, 0) = 0\n"
        "    AND ISNULL(bInvQuality, 0) = 0 AND (dEDate IS NULL OR dEDate > GETDATE())\n"
        "), dep AS (SELECT TOP 1 cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode),\n"
        "fx AS (SELECT cexch_name FROM dbo.foreigncurrency WHERE cexch_name = " + literal(fx) + ")\n"
        "SELECT TOP 1 N'ROW:' + dep.cDepCode + N'|' + i1.cInvCode + N'|' + i2.cInvCode + N'|' + fx.cexch_name AS v\n"
        "FROM dep CROSS JOIN fx JOIN invs AS i1 ON i1.rn = 1 JOIN invs AS i2 ON i2.rn = 2;\n"
    )


def req_first_line_sql(doc_id: int) -> str:
    """请购单首行 AutoID。"""
    return _one("CONVERT(varchar(20), MIN(AutoID))", f"FROM dbo.PU_AppVouchs WHERE ID = {safe_id(str(doc_id))}")


def req_mark_fx_sql(doc_id: int, exch: str, rate: str) -> str:
    """仅把本用例新建的请购单行标记为外币（测试后整张删除，不动既有数据）。"""
    did = safe_id(str(doc_id))
    safe_exch = exch.replace("'", "''")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.PU_AppVouchs SET cexch_name = N'{safe_exch}', iExchRate = {rate} WHERE ID = {did};\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), @@ROWCOUNT) AS v;\n"
    )


def req_state_sql(doc_id: int, line_id: int) -> str:
    """请购单表头备注与外币行：memo|exch|rate|qty。"""
    did, lid = safe_id(str(doc_id)), safe_id(str(line_id))
    expr = (
        "ISNULL(h.cMemo, N'') + N'|' + ISNULL(d.cexch_name, N'') + N'|' + "
        + _num("d.iExchRate", 4) + " + N'|' + " + _num("d.fQuantity", 2)
    )
    return _one(expr, f"FROM dbo.PU_AppVouch AS h JOIN dbo.PU_AppVouchs AS d ON d.ID = h.ID WHERE h.ID = {did} AND d.AutoID = {lid}")


def po_first_line_sql(poid: int) -> str:
    """采购订单首行 ID。"""
    return _one("CONVERT(varchar(20), MIN(ID))", f"FROM dbo.PO_Podetails WHERE POID = {safe_id(str(poid))}")


def purchase_edit_extra_samples() -> list[tuple[str, str]]:
    return [
        ("pu-ex-excess", pick_excess_sql()),
        ("pu-ex-overpo-set", over_po_set_sql("False", "True")),
        ("pu-ex-arr-last", arrival_last_line_sql(100)),
        ("pu-ex-po-first", po_first_line_sql(100)),
        ("pu-ex-stock2", pick_stock_two_sql()),
        ("pu-ex-qm03", qm03_pick_sql()),
        ("pu-ex-qm03-lvl", qm03_levels_sql(100, 200, 300)),
        ("pu-ex-fx-seed", fx_req_seed_sql("外币")),
        ("pu-ex-req-first", req_first_line_sql(100)),
        ("pu-ex-req-st", req_state_sql(100, 200)),
    ]
