"""发货单修改表头扩展自定义项 chdefineN（dispatch_hdefine_update）的回读 SQL。

只读；标识符是常量或经 head_col 校验的 chdefineN，id 只接受正整数（safe_id）再拼进 SQL。挑单沿用
dispatch_add_sql.pick_sql（样例在那里登记），订单行沿用 stock_plus_sql.so_line_sql。列按目录 sys.columns 查，
不写死类型和长度：文本列按字符计长度，日期列按 yyyy-MM-dd 输出（CONVERT 23）。
"""

from __future__ import annotations

import re

from co.e2e.casespec.stock_misc_sql import safe_id

TABLE = "DispatchList_extradefine"
# 用例要写的列（编号固定，账套没有的列跳过，响应说明里逐列写明）。
WANTED = ("chdefine1", "chdefine2", "chdefine3", "chdefine4")
_HEAD = re.compile(r"chdefine([1-9]|[1-9][0-9])\Z")


def head_col(name: str) -> str:
    """合规的 chdefineN（N 为 1 到 99、无前导零）转小写原样返回，否则空串。"""
    text = name.strip().lower()
    return text if _HEAD.fullmatch(text) else ""


def cols_sql(table: str = TABLE, wanted: tuple[str, ...] = WANTED) -> str:
    """扩展表（缺省 DispatchList_extradefine）里 wanted 中账套有的列：列名（小写）|类型|字符长度（-1 不限，非文本 0）|小数位，按列名。
    table 只能是常量，wanted 须是合规的 chdefineN。"""
    if any(head_col(name) != name for name in wanted):
        raise ValueError("扩展自定义项列名不合法")
    return catalog_sql(table, wanted)


def catalog_sql(table: str, wanted: tuple[str, ...]) -> str:
    """表里 wanted 中账套有的列，格式同 cols_sql。table、wanted 只能来自常量名单。"""
    chars = (
        "CASE WHEN c.max_length < 0 THEN -1 WHEN TYPE_NAME(c.system_type_id) IN (N'nchar', N'nvarchar') THEN c.max_length / 2"
        " WHEN TYPE_NAME(c.system_type_id) IN (N'char', N'varchar') THEN c.max_length ELSE 0 END"
    )
    names = ", ".join(f"N'{name}'" for name in wanted)
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + LOWER(c.name) + N'|' + TYPE_NAME(c.system_type_id) + N'|' + "
        f"CONVERT(varchar(20), {chars}) + N'|' + CONVERT(varchar(5), c.scale) AS v\nFROM sys.columns AS c\n"
        f"WHERE c.object_id = OBJECT_ID(N'dbo.{table}', N'U') AND LOWER(c.name) IN ({names})\n"
        "ORDER BY c.name;\n"
    )


def absent_col_sql(table: str = TABLE) -> str:
    """表（常量，缺省 DispatchList_extradefine）存在时 chdefine1–99 里账套没有的一列（编号最大的），给拒绝用例；
    全都有或没有这张表时没有行。"""
    values = ", ".join(f"(N'chdefine{n}')" for n in range(1, 100))
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + n.c AS v\n"
        f"FROM (VALUES {values}) AS n(c)\n"
        f"WHERE OBJECT_ID(N'dbo.{table}', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.{table}', n.c) IS NULL\n"
        "ORDER BY LEN(n.c) DESC, n.c DESC;\n"
    )


def col_expr(col: str, kind: str) -> str:
    """扩展表别名 x 上一列的输出表达式（日期 yyyy-MM-dd，其余去空白的文本，空为空串）。"""
    if head_col(col) != col or not kind:
        raise ValueError("扩展自定义项列名或类型不合法")
    if kind == "date":
        return f"ISNULL(CONVERT(varchar(10), x.{col}, 23), N'')"
    return f"ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(200), x.{col}))), N'')"


def head_sql(dl: str, cols: list[tuple[str, str]]) -> str:
    """发货单表头：审核人（空为未审核）|cols 各列的值（日期 yyyy-MM-dd，没有扩展行时空）。单据不在时没有行。"""
    if not cols:
        raise ValueError("至少一列")
    expr = "ISNULL(LTRIM(RTRIM(h.cVerifier)), N'')"
    for col, kind in cols:
        expr += " + N'|' + " + col_expr(col, kind)
    frm = f"FROM dbo.DispatchList AS h LEFT JOIN dbo.{TABLE} AS x ON x.DLID = h.DLID WHERE h.DLID = {safe_id(dl)}"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def by_line_sql(so_line: str) -> str:
    """挂这条订单行的发货单：DLID|审核人（空为未审核），按 DLID。清理前对账，找出响应没给 id 或审核结果不明的发货单。"""
    frm = (
        "FROM dbo.DispatchList AS h WHERE h.DLID IN (SELECT b.DLID FROM dbo.DispatchLists AS b"
        f" WHERE b.iSOsID = {safe_id(so_line)}) ORDER BY h.DLID"
    )
    expr = "CONVERT(varchar(20), h.DLID) + N'|' + ISNULL(LTRIM(RTRIM(h.cVerifier)), N'')"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def mod_col_sql() -> str:
    """DispatchList 有没有修改系统时间列 dmodifysystime：1 有、0 没有（没有时不查 mod_time_sql）。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CASE WHEN COL_LENGTH(N'dbo.DispatchList', N'dmodifysystime') IS NULL"
        " THEN N'0' ELSE N'1' END AS v;\n"
    )


def mod_time_sql(dl: str) -> str:
    """发货单表头的修改系统时间（yyyy-MM-dd HH:mm:ss.fff，空为没有）：幂等重放不应再改它。"""
    expr = "ISNULL(CONVERT(varchar(23), h.dmodifysystime, 121), N'')"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.DispatchList AS h WHERE h.DLID = {safe_id(dl)};\n"


def gone_sql(dl: str) -> str:
    """清理后的残留：这张发货单的表头行数|扩展表行数，干净时 0|0。"""
    doc = safe_id(dl)
    ext = (
        f"CASE WHEN OBJECT_ID(N'dbo.{TABLE}', N'U') IS NULL THEN N'0' ELSE"
        f" (SELECT CONVERT(varchar(20), COUNT(*)) FROM dbo.{TABLE} AS x WHERE x.DLID = {doc}) END"
    )
    head = f"(SELECT CONVERT(varchar(20), COUNT(*)) FROM dbo.DispatchList AS h WHERE h.DLID = {doc})"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {head} + N'|' + {ext} AS v;\n"


def dispatch_hdefine_samples() -> list[tuple[str, str]]:
    return [
        ("dlhd-cols", cols_sql()),
        ("dlhd-absent", absent_col_sql()),
        ("dlhd-head", head_sql("101", [("chdefine1", "text"), ("chdefine3", "number"), ("chdefine4", "date")])),
        ("dlhd-gone", gone_sql("101")),
        ("dlhd-by-line", by_line_sql("100")),
        ("dlhd-mod-col", mod_col_sql()),
        ("dlhd-mod-time", mod_time_sql("101")),
    ]
