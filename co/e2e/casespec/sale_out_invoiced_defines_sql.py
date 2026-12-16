"""销售出库单已有下游发票时仅改表头自定义项（sale_out_invoiced_defines）的回读 SQL。

只读；标识符是常量或经 head_col 校验的 chdefineN，主键只接受正整数（safe_id）再拼进 SQL。
"""

from __future__ import annotations

from co.e2e.casespec.dispatch_hdefine_update_sql import col_expr, cols_sql, head_col
from co.e2e.casespec.stock_misc_sql import safe_id

TABLE = "rdrecord32_extradefine"
# 优先选文本 / 日期 / 数值扩展列，账套没有的列自动跳过。
WANTED = ("chdefine9", "chdefine10", "chdefine1", "chdefine4", "chdefine5", "chdefine6")


def out_extra_cols_sql() -> str:
    """rdrecord32_extradefine 里 WANTED 中账套有的列：列名|类型|字符长度|小数位。"""
    return cols_sql(TABLE, WANTED)


def out_state_sql(out_id: str, cols: list[tuple[str, str]]) -> str:
    """销售出库单表头：审核人 cHandler|cDefine1|所选扩展列（没有扩展行时为空）。"""
    expr = "ISNULL(LTRIM(RTRIM(h.cHandler)), N'') + N'|' + ISNULL(LTRIM(RTRIM(h.cDefine1)), N'')"
    for col, kind in cols:
        if head_col(col) != col:
            raise ValueError("扩展自定义项列名不合法")
        expr += " + N'|' + " + col_expr(col, kind)
    frm = f"FROM dbo.rdrecord32 AS h LEFT JOIN dbo.{TABLE} AS x ON x.ID = h.ID WHERE h.ID = {safe_id(out_id)}"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def out_invoice_link_sql(out_id: str, inv_id: str) -> str:
    """出库行与下游发票行关联：AutoID|iQuantity|fSettleQty|SaleBillVouchs.isaleoutid。"""
    oid = safe_id(out_id)
    iid = safe_id(inv_id)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(20), r.AutoID) + N'|' "
        "+ CONVERT(varchar(40), CAST(ISNULL(r.iQuantity, 0) AS decimal(20, 4))) + N'|' "
        "+ CONVERT(varchar(40), CAST(ISNULL(r.fSettleQty, 0) AS decimal(20, 4))) + N'|' "
        "+ CONVERT(varchar(20), ISNULL(s.isaleoutid, 0)) AS v\n"
        f"FROM dbo.rdrecords32 AS r LEFT JOIN dbo.SaleBillVouchs AS s ON s.isaleoutid = r.AutoID AND s.SBVID = {iid}\n"
        f"WHERE r.ID = {oid} ORDER BY r.AutoID;\n"
    )


def sale_out_invoiced_defines_samples() -> list[tuple[str, str]]:
    return [
        ("soid-cols", out_extra_cols_sql()),
        ("soid-state", out_state_sql("101", [("chdefine9", "text"), ("chdefine10", "date")])),
        ("soid-link", out_invoice_link_sql("101", "202")),
    ]
