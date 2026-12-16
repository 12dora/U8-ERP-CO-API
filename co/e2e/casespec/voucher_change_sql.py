"""已审核单据变更（voucher_change）的回读 SQL。

只读；表名、列名是常量，id 只接受正整数（safe_id），再拼进 SQL。一行 ROW:数量合计|已审核|有变更人|变更原因。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

# 单据类型 → (表头, 表体, 主键列, 变更原因列；没有的写空串)。
_TABLES = {
    "dispatch": ("DispatchList", "DispatchLists", "DLID", "h.cChangeMemo"),
    "sale_order": ("SO_SOMain", "SO_SODetails", "ID", "N''"),
    "purchase_order": ("PO_Pomain", "PO_Podetails", "POID", "N''"),
    "arrival": ("PU_ArrivalVouch", "PU_ArrivalVouchs", "ID", "N''"),
}
STATE_COLS = 4


def state_sql(kind: str, doc: str) -> str:
    """表体数量合计|已审核（cVerifier 有值为 1）|有变更人（cChanger 有值为 1）|变更原因（只有发货单）。"""
    head, body, key, memo = _TABLES[kind]
    qty = f"(SELECT SUM(ISNULL(b.iQuantity, 0)) FROM dbo.{body} AS b WHERE b.{key} = h.{key})"
    expr = (
        f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({qty}, 0)))"
        " + N'|' + CASE WHEN ISNULL(LTRIM(RTRIM(h.cVerifier)), N'') = N'' THEN N'0' ELSE N'1' END"
        " + N'|' + CASE WHEN ISNULL(LTRIM(RTRIM(h.cChanger)), N'') = N'' THEN N'0' ELSE N'1' END"
        f" + N'|' + ISNULL(CONVERT(nvarchar(120), {memo}), N'')"
    )
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.{head} AS h WHERE h.{key} = {safe_id(doc)};\n"


def fh_sql(so: str) -> str:
    """销售订单各行累计发货数量 iFHQuantity 的合计。"""
    expr = "CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(SUM(d.iFHQuantity), 0)))"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.SO_SODetails AS d WHERE d.ID = {safe_id(so)};\n"


def po_arr_sql(po_line: str) -> str:
    """采购订单行累计到货数量 iArrQTY。"""
    expr = "CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(d.iArrQTY, 0)))"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.PO_Podetails AS d WHERE d.ID = {safe_id(po_line)};\n"


def arr_line_sql(arr: str) -> str:
    """到货单第一行主键 Autoid。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), Autoid) AS v\n"
        f"FROM dbo.PU_ArrivalVouchs WHERE ID = {safe_id(arr)} ORDER BY Autoid;\n"
    )


def voucher_change_samples() -> list[tuple[str, str]]:
    return [
        ("vc-state-dispatch", state_sql("dispatch", "100")),
        ("vc-state-so", state_sql("sale_order", "100")),
        ("vc-state-po", state_sql("purchase_order", "100")),
        ("vc-state-arrival", state_sql("arrival", "100")),
        ("vc-fh", fh_sql("100")),
        ("vc-po-arr", po_arr_sql("100")),
        ("vc-arr-line", arr_line_sql("100")),
    ]
