"""蓝字销售发票生单指定价税合计 isum、写扩展自定义项（invoice_sum）的回读 SQL。

只读；标识符是常量（表体 cbdefine1–3、表头 chdefine1），id 只接受正整数（safe_id）再拼进 SQL。
挑单沿用 dispatch_add_sql.pick_sql，累计开票沿用 invoice_multi_sql.settle_sql（样例都在那里登记）。
金额、单价、数量统一 decimal(38,6) 文本；扩展自定义项按库里的原值转文本（列类型由账套的自定义项决定）。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

BODY_COLS = ("cbdefine1", "cbdefine2", "cbdefine3")
HEAD_COL = "chdefine1"
# 写进表头文本列的值的长度（E2ES + 4 位十六进制），列宽不够时不带。
TEXT_WIDTH = 8
_INTS = "N'int', N'smallint', N'tinyint', N'bigint'"
_FRACS = "N'float', N'real', N'money'"
_TEXTS = "N'char', N'nchar', N'varchar', N'nvarchar'"


def _dec(expr: str) -> str:
    return f"ISNULL(CONVERT(varchar(40), CONVERT(decimal(38,6), {expr})), N'')"


def _kind(table: str, col: str) -> str:
    """列的种类：n 可带小数的数值、i 整数（含 0 位小数的 decimal）、t 文本（至少 TEXT_WIDTH 个字符）、空串为没有该列或不合用。"""
    chars = "CASE WHEN TYPE_NAME(c.system_type_id) IN (N'nchar', N'nvarchar') THEN c.max_length / 2 ELSE c.max_length END"
    pick = (
        f"CASE WHEN TYPE_NAME(c.system_type_id) IN ({_FRACS}) THEN N'n'"
        " WHEN TYPE_NAME(c.system_type_id) IN (N'decimal', N'numeric') AND c.scale > 0 THEN N'n'"
        f" WHEN TYPE_NAME(c.system_type_id) IN ({_INTS}, N'decimal', N'numeric') THEN N'i'"
        f" WHEN TYPE_NAME(c.system_type_id) IN ({_TEXTS}) AND (c.max_length < 0 OR {chars} >= {TEXT_WIDTH}) THEN N't'"
        " ELSE N'' END"
    )
    return (
        f"ISNULL((SELECT TOP (1) {pick} FROM sys.columns AS c"
        f" WHERE c.object_id = OBJECT_ID(N'dbo.{table}', N'U') AND LOWER(c.name) = N'{col}'), N'')"
    )


def cols_sql() -> str:
    """账套的扩展自定义项列：cbdefine1|cbdefine2|cbdefine3|chdefine1 各自的种类（n / i / t / 空）。"""
    parts = [_kind("SaleBillVouchs_extradefine", col) for col in BODY_COLS] + [_kind("SaleBillVouch_extradefine", HEAD_COL)]
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + " + N'|' + ".join(parts) + " AS v;\n"


def price_sql(line: str) -> str:
    """发货行的含税单价 iTaxUnitPrice。"""
    frm = f"FROM dbo.DispatchLists AS d WHERE d.iDLsID = {safe_id(line)}"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + _dec("d.iTaxUnitPrice") + " AS v\n" + frm + ";\n"


def line_count_sql(line: str) -> str:
    """指向该发货行的发票行数（预演、被拒前后应不变）。"""
    frm = f"FROM dbo.SaleBillVouchs AS b WHERE b.iDLsID = {safe_id(line)}"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v\n" + frm + ";\n"


def money_sql(inv: str) -> str:
    """发票每一行：数量|价税合计|含税单价|无税金额|税额（按 AutoID）。"""
    cols = ("b.iQuantity", "b.iSum", "b.iTaxUnitPrice", "b.iMoney", "b.iTax")
    expr = " + N'|' + ".join(_dec(col) for col in cols)
    frm = f"FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(inv)} ORDER BY b.AutoID"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def defines_sql(inv: str, body: tuple[str, ...], head: bool) -> str:
    """发票（只有一行）的扩展自定义项：body 各列的值，head 为真时末尾再加表头 chdefine1 的值；列名只收常量表里的。"""
    if any(col not in BODY_COLS for col in body):
        raise ValueError("扩展自定义项列名不合法")
    vals = [f"ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(60), x.{col}))), N'')" for col in body]
    if head:
        vals.append(f"ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(60), y.{HEAD_COL}))), N'')")
    expr = " + N'|' + ".join(vals) if vals else "N''"
    frm = (
        "FROM dbo.SaleBillVouchs AS b"
        " LEFT JOIN dbo.SaleBillVouchs_extradefine AS x ON x.AutoID = b.AutoID" if body else "FROM dbo.SaleBillVouchs AS b"
    )
    if head:
        frm += " LEFT JOIN dbo.SaleBillVouch_extradefine AS y ON y.SBVID = b.SBVID"
    frm += f" WHERE b.SBVID = {safe_id(inv)} ORDER BY b.AutoID"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def invoice_sum_samples() -> list[tuple[str, str]]:
    return [
        ("is-cols", cols_sql()),
        ("is-price", price_sql("100")),
        ("is-line-count", line_count_sql("100")),
        ("is-money", money_sql("101")),
        ("is-defines", defines_sql("101", BODY_COLS, True)),
        ("is-defines-head", defines_sql("101", (), True)),
    ]
