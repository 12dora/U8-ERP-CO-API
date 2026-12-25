"""采购多来源生单用例（pu_multi_source）的挑单与回读 SQL。

只读。都返回一行 ROW:a|b|…，读不到返回空。id 只接受正整数（safe_id），再拼进 SQL。
自建单据的挑单沿用 pu_settle_manual_sql.pick_sql（不批次、不保质期、不需来料检验的外购存货）。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot

HEAD_COLS = 4
LINE_COLS = 4
CHECK_COLS = 5


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({expr}, 0)))"


def _order_state(code: str) -> str:
    """单据上的订单号：none 空，same 就是给出的那张订单，other 别的。"""
    return f"CASE WHEN ISNULL({code}, N'') = N'' THEN N'none' WHEN {code} = p.cPOID THEN N'same' ELSE N'other' END"


def other_vendor_sql(vendor: str) -> str:
    """另一家没有停用的供应商。"""
    code = safe_lot(vendor)
    return _one("MIN(v.cVenCode)", f"FROM dbo.Vendor AS v WHERE v.dEndDate IS NULL AND v.cVenCode <> N'{code}'")


def po_sums_sql(line: int) -> str:
    """采购订单行：累计到货 iArrQTY|累计入库 iReceivedQTY（U8 在生成、修改、删除下游单据时回写）。"""
    return _one(_qty("d.iArrQTY") + " + N'|' + " + _qty("d.iReceivedQTY"),
                f"FROM dbo.PO_Podetails AS d WHERE d.ID = {safe_id(str(line))}")


def rd_head_sql(doc: int, order: int) -> str:
    """采购入库单表头：订单号状态|到货单号 cARVCode|到货单主键 ipurarriveid|检验单号 cChkCode（空写 -）。"""
    expr = (
        _order_state("h.cOrderCode") + " + N'|' + ISNULL(NULLIF(h.cARVCode, N''), N'-') + N'|'"
        " + ISNULL(CONVERT(varchar(20), h.ipurarriveid), N'-') + N'|' + ISNULL(NULLIF(h.cChkCode, N''), N'-')"
    )
    return _one(expr, f"FROM dbo.RdRecord01 AS h JOIN dbo.PO_Pomain AS p ON p.POID = {safe_id(str(order))} WHERE h.ID = {safe_id(str(doc))}")


def rd_row_sql(doc: int, order_line: int) -> str:
    """采购入库单里指向该订单行的行：行数|数量|订单号状态|到货行 iArrsId（空写 0）。"""
    expr = (
        "CONVERT(varchar(10), COUNT(*)) + N'|' + " + _qty("SUM(b.iQuantity)")
        + " + N'|' + ISNULL(MIN(" + _order_state("b.cPOID") + "), N'none') + N'|' + CONVERT(varchar(20), ISNULL(MIN(b.iArrsId), 0))"
    )
    frm = (
        "FROM dbo.rdrecords01 AS b JOIN dbo.PO_Podetails AS d ON d.ID = b.iPOsID JOIN dbo.PO_Pomain AS p ON p.POID = d.POID"
        f" WHERE b.ID = {safe_id(str(doc))} AND b.iPOsID = {safe_id(str(order_line))}"
    )
    return _one(expr, frm)


def arr_head_sql(doc: int, order: int) -> str:
    """到货单表头 cpocode 的订单号状态。"""
    return _one(_order_state("h.cpocode"),
                f"FROM dbo.PU_ArrivalVouch AS h JOIN dbo.PO_Pomain AS p ON p.POID = {safe_id(str(order))} WHERE h.ID = {safe_id(str(doc))}")


def arr_row_sql(doc: int, order_line: int) -> str:
    """到货单里指向该订单行的行：行数|数量|订单号状态|到货行 Autoid（空写 0）。"""
    expr = (
        "CONVERT(varchar(10), COUNT(*)) + N'|' + " + _qty("SUM(s.iQuantity)")
        + " + N'|' + ISNULL(MIN(" + _order_state("s.cordercode") + "), N'none') + N'|' + CONVERT(varchar(20), ISNULL(MIN(s.Autoid), 0))"
    )
    frm = (
        "FROM dbo.PU_ArrivalVouchs AS s JOIN dbo.PO_Podetails AS d ON d.ID = s.iPOsID JOIN dbo.PO_Pomain AS p ON p.POID = d.POID"
        f" WHERE s.ID = {safe_id(str(doc))} AND s.iPOsID = {safe_id(str(order_line))}"
    )
    return _one(expr, frm)


def check_pair_sql() -> str:
    """两张可入库的来料检验单（来自不同到货行，同供应商、币种、汇率、业务类型，存货不批次不保质期）：
    检验单 1|检验单 2|订单行 1|订单行 2|普通仓库（不带货位）。"""
    left = "ISNULL({0}.FREGQUANTITY, 0) + ISNULL({0}.FCONQUANTIY, 0) - ISNULL({0}.FsumQuantity, 0)"
    ready = (
        "{0}.CVOUCHTYPE = 'QM03' AND ISNULL({0}.CVERIFIER, N'') <> N'' AND {0}.CSOURCE = N'到货单'"
        " AND ISNULL({0}.BMERGECHECKFLAG, 0) = 0 AND " + left + " >= 1"
    )
    source = (
        "JOIN dbo.PU_ArrivalVouchs AS s{0} ON s{0}.Autoid = q{0}.SOURCEAUTOID AND ISNULL(s{0}.cbCloser, N'') = N'' AND s{0}.iPOsID > 0\n"
        "JOIN dbo.PU_ArrivalVouch AS h{0} ON h{0}.ID = s{0}.ID\n"
        "JOIN dbo.Inventory AS i{0} ON i{0}.cInvCode = s{0}.cInvCode AND ISNULL(i{0}.bInvBatch, 0) = 0"
        " AND ISNULL(i{0}.bInvQuality, 0) = 0\n"
    )
    frm = (
        "FROM dbo.QMCHECKVOUCHER AS q1\n" + source.format("1")
        + "JOIN dbo.QMCHECKVOUCHER AS q2 ON q2.ID > q1.ID AND q2.SOURCEAUTOID <> q1.SOURCEAUTOID\n" + source.format("2")
        + "CROSS APPLY (SELECT TOP (1) w.cWhCode FROM dbo.Warehouse AS w WHERE ISNULL(w.bWhPos, 0) = 0"
        " AND w.dWhEndDate IS NULL ORDER BY w.cWhCode) AS wh\n"
        "WHERE " + ready.format("q1") + " AND " + ready.format("q2")
        + "\n AND h1.cVenCode = h2.cVenCode AND h1.cexch_name = h2.cexch_name AND h1.iExchRate = h2.iExchRate"
        " AND h1.cBusType = h2.cBusType AND s1.iPOsID <> s2.iPOsID\nORDER BY q1.ID DESC, q2.ID DESC"
    )
    cols = ("q1.ID", "q2.ID", "s1.iPOsID", "s2.iPOsID")
    expr = " + N'|' + ".join(f"CONVERT(varchar(20), {col})" for col in cols) + " + N'|' + wh.cWhCode"
    return "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def check_row_sql(doc: int, check: int) -> str:
    """采购入库单里指向该检验单的行：行数|检验单累计入库 FsumQuantity。"""
    chk = safe_id(str(check))
    expr = (
        f"CONVERT(varchar(10), (SELECT COUNT(*) FROM dbo.rdrecords01 AS b WHERE b.ID = {safe_id(str(doc))} AND b.iCheckIdBaks = q.ID))"
        " + N'|' + " + _qty("q.FsumQuantity")
    )
    return _one(expr, f"FROM dbo.QMCHECKVOUCHER AS q WHERE q.ID = {chk}")


def pu_multi_samples() -> list[tuple[str, str]]:
    return [
        ("pu-multi-vendor", other_vendor_sql("S900001")),
        ("pu-multi-po-sums", po_sums_sql(100)),
        ("pu-multi-rd-head", rd_head_sql(100, 200)),
        ("pu-multi-rd-row", rd_row_sql(100, 200)),
        ("pu-multi-arr-head", arr_head_sql(100, 200)),
        ("pu-multi-arr-row", arr_row_sql(100, 200)),
        ("pu-multi-check-pair", check_pair_sql()),
        ("pu-multi-check-row", check_row_sql(100, 200)),
    ]
