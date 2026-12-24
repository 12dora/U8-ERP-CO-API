"""销售出库生单指定单号（compose_sale_out_code）的回读 SQL：可用的表头自定义项、出库单表头与表体逐字段快照。

只读；表名是常量，列名取自固定名单（cdefine1–16、chdefine1–99 和下面的常量），账套没有的列按列目录跳过，id 只接受正整数（safe_id）。
"""

from __future__ import annotations

from co.e2e.casespec.dispatch_hdefine_update_sql import catalog_sql
from co.e2e.casespec.sale_out_hdefine_update_sql import TABLE as EXTRA
from co.e2e.casespec.stock_misc_sql import safe_id

HEAD = "rdrecord32"
BODY = "rdrecords32"
_BASE_DEFINES = tuple(f"cdefine{n}" for n in range(1, 17))
_EXTRA_DEFINES = tuple(f"chdefine{n}" for n in range(1, 100))
_HEAD_FIELDS = (
    "ccode", "ddate", "cmemo", "cmaker", "dnmaketime", "chandler", "dveridate", "dnverifytime", "cmodifyperson", "dmodifydate",
    "dnmodifytime", "cwhcode", "ccuscode", "cdlcode", "csysbarcode",
)
_BODY_FIELDS = (
    "idlsid", "cinvcode", "iquantity", "inum", "iunitcost", "iprice", "ipunitcost", "ipprice", "cbatch", "cposition",
    "fsettleqty", "cbsysbarcode",
)
_FIELDS = {HEAD: _HEAD_FIELDS + _BASE_DEFINES, EXTRA: _EXTRA_DEFINES, BODY: _BODY_FIELDS}
_DATES = frozenset(("date", "datetime", "smalldatetime", "datetime2"))
_FLOATS = frozenset(("float", "real"))


def fields_sql(table: str) -> str:
    """表（HEAD、EXTRA、BODY）里账套有的列：列名|类型|字符长度|小数位。"""
    return catalog_sql(table, _FIELDS[table])


def _value(alias: str, name: str, type_name: str) -> str:
    low = type_name.strip().lower()
    if low in _DATES:
        return f"CONVERT(nvarchar(400), CONVERT(varchar(23), {alias}.{name}, 121))"
    if low in _FLOATS:
        return f"CONVERT(nvarchar(400), CONVERT(varchar(60), {alias}.{name}, 2))"
    return f"CONVERT(nvarchar(400), {alias}.{name})"


def _values(alias: str, table: str, cols: list[tuple[str, str]]) -> str:
    if any(name not in _FIELDS[table] for name, _type in cols):
        raise ValueError("列名不在名单里")
    return ", ".join(f"(N'{name}', {_value(alias, name, type_name)})" for name, type_name in cols)


def head_fields_sql(doc: str, base: list[tuple[str, str]], extra: list[tuple[str, str]]) -> str:
    """出库单表头每个字段一行：字段名=值（空为空串）。单据不在时没有行。base、extra 是（列名, 类型）。"""
    values = _values("h", HEAD, base) + (", " + _values("x", EXTRA, extra) if extra else "")
    join = f" LEFT JOIN dbo.{EXTRA} AS x ON x.ID = h.ID" if extra else ""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + f.n + N'=' + ISNULL(LTRIM(RTRIM(f.v)), N'') AS v\n"
        f"FROM dbo.{HEAD} AS h{join}\nCROSS APPLY (VALUES {values}) AS f(n, v)\nWHERE h.ID = {safe_id(doc)};\n"
    )


def body_fields_sql(doc: str, cols: list[tuple[str, str]]) -> str:
    """出库单表体每行每个字段一行：行主键.字段名=值。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) + N'.' + f.n + N'=' + ISNULL(LTRIM(RTRIM(f.v)), N'') AS v\n"
        f"FROM dbo.{BODY} AS b\nCROSS APPLY (VALUES {_values('b', BODY, cols)}) AS f(n, v)\n"
        f"WHERE b.ID = {safe_id(doc)} ORDER BY b.AutoID;\n"
    )


def compose_sale_out_code_samples() -> list[tuple[str, str]]:
    return [
        ("soc-head-cols", fields_sql(HEAD)),
        ("soc-extra-cols", fields_sql(EXTRA)),
        ("soc-body-cols", fields_sql(BODY)),
        ("soc-head", head_fields_sql("101", [("ccode", "nvarchar"), ("ddate", "datetime")], [("chdefine1", "float")])),
        ("soc-body", body_fields_sql("101", [("iquantity", "decimal")])),
    ]
