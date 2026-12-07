"""销售出库单修改表头扩展自定义项 chdefineN（sale_out_hdefine_update）的回读 SQL。

只读；标识符是常量或经 head_col 校验的 chdefineN，id 只接受正整数（safe_id）再拼进 SQL。列目录、缺列沿用
dispatch_hdefine_update_sql（换成 rdrecord32_extradefine），挑单沿用 dispatch_add_sql.pick_sql，订单行、发货行沿用
stock_plus_sql。销售出库单表头 rdrecord32 主键 ID，审核人 cHandler；扩展表 rdrecord32_extradefine 按 ID 关联。
"""

from __future__ import annotations

from co.e2e.casespec.dispatch_hdefine_update_sql import absent_col_sql, col_expr, cols_sql, head_col
from co.e2e.casespec.stock_misc_sql import safe_id

TABLE = "rdrecord32_extradefine"
# 用例要写的列（编号固定，账套没有的列跳过，响应说明里逐列写明）。
WANTED = ("chdefine5", "chdefine6", "chdefine7", "chdefine8")


def out_cols_sql() -> str:
    """rdrecord32_extradefine 里 WANTED 中账套有的列：列名|类型|字符长度|小数位（同 dispatch_hdefine_update_sql.cols_sql）。"""
    return cols_sql(TABLE, WANTED)


def out_absent_sql() -> str:
    """rdrecord32_extradefine 存在时 chdefine1–99 里账套没有的一列（编号最大的）；全都有或没有这张表时没有行。"""
    return absent_col_sql(TABLE)


def out_head_sql(out: str, cols: list[tuple[str, str]]) -> str:
    """销售出库单表头：审核人 cHandler（空为未审核）|cols 各列的值（没有扩展行时空）。单据不在时没有行。"""
    if not cols:
        raise ValueError("至少一列")
    expr = "ISNULL(LTRIM(RTRIM(h.cHandler)), N'')"
    for col, kind in cols:
        if head_col(col) != col:
            raise ValueError("扩展自定义项列名不合法")
        expr += " + N'|' + " + col_expr(col, kind)
    frm = f"FROM dbo.rdrecord32 AS h LEFT JOIN dbo.{TABLE} AS x ON x.ID = h.ID WHERE h.ID = {safe_id(out)}"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def outs_by_line_sql(dl_line: str) -> str:
    """挂这条发货行的销售出库单：ID|审核人（空为未审核），按 ID。清理前对账，找出响应没给 id 或审核结果不明的出库单。"""
    frm = (
        "FROM dbo.rdrecord32 AS h WHERE h.ID IN (SELECT b.ID FROM dbo.rdrecords32 AS b"
        f" WHERE b.iDLsID = {safe_id(dl_line)}) ORDER BY h.ID"
    )
    expr = "CONVERT(varchar(20), h.ID) + N'|' + ISNULL(LTRIM(RTRIM(h.cHandler)), N'')"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def out_gone_sql(out: str) -> str:
    """清理后的残留：这张出库单的表头行数|扩展表行数，干净时 0|0。"""
    doc = safe_id(out)
    ext = (
        f"CASE WHEN OBJECT_ID(N'dbo.{TABLE}', N'U') IS NULL THEN N'0' ELSE"
        f" (SELECT CONVERT(varchar(20), COUNT(*)) FROM dbo.{TABLE} AS x WHERE x.ID = {doc}) END"
    )
    head = f"(SELECT CONVERT(varchar(20), COUNT(*)) FROM dbo.rdrecord32 AS h WHERE h.ID = {doc})"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {head} + N'|' + {ext} AS v;\n"


def sale_out_hdefine_samples() -> list[tuple[str, str]]:
    return [
        ("sohd-cols", out_cols_sql()),
        ("sohd-absent", out_absent_sql()),
        ("sohd-head", out_head_sql("101", [("chdefine5", "number"), ("chdefine6", "text"), ("chdefine8", "date")])),
        ("sohd-by-line", outs_by_line_sql("100")),
        ("sohd-gone", out_gone_sql("101")),
    ]
