"""发货单生成的销售发票关联销售出库行与本单位开户银行（invoice_out_link）的回读 SQL。

只读；id 只接受正整数（safe_id），再拼进 SQL。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id


def out_state_sql(dl_line: str, take: int = 1) -> str:
    """发货行第一条剩余可开票数量 >= 1 的销售出库行（与桥 SaleOutLink.Pick 同一个顺序和条件，开票数量 take）：
    AutoID|出库单 ID|出库单号|已开票数量 fSettleQty|出库数量；没有返回空。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), r.AutoID) + N'|' + CONVERT(varchar(20), r.ID)\n"
        "  + N'|' + LTRIM(RTRIM(h.cCode))\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(r.fSettleQty, 0)))\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), r.iQuantity)) AS v\n"
        "FROM dbo.rdrecords32 AS r JOIN dbo.rdrecord32 AS h ON h.ID = r.ID\n"
        f"WHERE r.iDLsID = {safe_id(dl_line)} AND ISNULL(r.iQuantity, 0) > 0\n"
        f"  AND r.iQuantity - ISNULL(r.fSettleQty, 0) >= {int(take)} ORDER BY r.AutoID;\n"
    )


def out_verified_sql(out_id: str) -> str:
    """销售出库单是否已审核（1/0，没有该单返回空）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CASE WHEN LTRIM(RTRIM(ISNULL(cHandler, N''))) <> N'' THEN N'1' ELSE N'0' END AS v\n"
        f"FROM dbo.rdrecord32 WHERE ID = {safe_id(out_id)};\n"
    )


def out_settled_sql(out_line: str) -> str:
    """销售出库行的已开票数量 fSettleQty（没有该行返回空）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(fSettleQty, 0))) AS v\n"
        f"FROM dbo.rdrecords32 WHERE AutoID = {safe_id(out_line)};\n"
    )


def inv_link_sql(inv: str, dl_line: str) -> str:
    """发票上该发货行的关联：行 isaleoutid|行 cbsaleout|表头 csaleout|表头 cBCode|行数量。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + ISNULL(CONVERT(varchar(20), b.isaleoutid), N'')\n"
        "  + N'|' + ISNULL(LTRIM(RTRIM(b.cbsaleout)), N'')\n"
        "  + N'|' + ISNULL(LTRIM(RTRIM(h.cSaleOut)), N'')\n"
        "  + N'|' + ISNULL(LTRIM(RTRIM(h.cBCode)), N'')\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), b.iQuantity)) AS v\n"
        "FROM dbo.SaleBillVouchs AS b JOIN dbo.SaleBillVouch AS h ON h.SBVID = b.SBVID\n"
        f"WHERE b.SBVID = {safe_id(inv)} AND b.iDLsID = {safe_id(dl_line)};\n"
    )


def want_bank_sql(dlid: str) -> str:
    """期望的本单位开户银行：来源发货单的 cBCode；它为空时取本账套 Bank 表首个未停用银行（U8 客户端同款 top 1 … where bBFlag=0）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + ISNULL(NULLIF(LTRIM(RTRIM(d.cBCode)), N''), ISNULL((SELECT TOP (1) cBCode FROM dbo.Bank WHERE bBFlag = 0), N'')) AS v\n"
        f"FROM dbo.DispatchList AS d WHERE d.DLID = {safe_id(dlid)};\n"
    )


def invoice_out_link_samples() -> list[tuple[str, str]]:
    return [
        ("iol-out-state", out_state_sql("100")),
        ("iol-out-settled", out_settled_sql("100")),
        ("iol-out-verified", out_verified_sql("100")),
        ("iol-inv-link", inv_link_sql("101", "100")),
        ("iol-want-bank", want_bank_sql("100")),
    ]
