"""取消货位用例（stock_pos_clear）的挑单与回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id），再拼进 SQL。其他入库的挑单沿用 stock_misc_sql.binned_in_src_sql，
其他出库沿用 stock_binned_sql.oout_pick_sql，货位存量、现存量沿用 binned_sale_out_sql。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

# 单据短码 → 表头表、表体表。
_TABLES = {"01": ("RdRecord01", "rdrecords01"), "08": ("RdRecord08", "rdrecords08"), "09": ("RdRecord09", "rdrecords09")}


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _tables(vt: str) -> tuple[str, str]:
    if vt not in _TABLES:
        raise ValueError("单据短码不合法")
    return _TABLES[vt]


def ledger_sql(vt: str, doc: str) -> str:
    """该单据在货位台账 InvPosition 里的行数。"""
    _tables(vt)
    frm = f"FROM dbo.InvPosition AS p WHERE p.RdID = {safe_id(doc)} AND p.cvouchtype = N'{vt}'"
    return _one("CONVERT(varchar(10), COUNT(*))", frm)


def filled_sql(vt: str, doc: str) -> str:
    """表体里货位 cPosition 非空的行数。"""
    body = _tables(vt)[1]
    frm = f"FROM dbo.{body} AS b WHERE b.ID = {safe_id(doc)} AND LTRIM(RTRIM(ISNULL(b.cPosition, N''))) <> N''"
    return _one("CONVERT(varchar(10), COUNT(*))", frm)


def head_sql(vt: str, doc: str) -> str:
    """单据表头行数（取消货位之后单据应仍在）。"""
    head = _tables(vt)[0]
    return _one("CONVERT(varchar(10), COUNT(*))", f"FROM dbo.{head} AS h WHERE h.ID = {safe_id(doc)}")


def line_ids_sql(vt: str, doc: str) -> str:
    """表体最小、最大行主键（两行单据的两行）：最小|最大。"""
    body = _tables(vt)[1]
    expr = "CONVERT(varchar(20), MIN(b.AutoID)) + N'|' + CONVERT(varchar(20), MAX(b.AutoID))"
    return _one(expr, f"FROM dbo.{body} AS b WHERE b.ID = {safe_id(doc)}")


def _closed_one(kind: str, vt: str) -> str:
    # 库存已结账月份里、货位仓库、有货位台账的最新一张单据（按自然月对结账标志）。
    return f"""SELECT TOP (1) N'{kind}' AS kind, h.ID AS id FROM dbo.{_TABLES[vt][0]} AS h
  JOIN dbo.Warehouse AS w ON w.cWhCode = h.cWhCode AND w.bWhPos = 1
  JOIN dbo.GL_mend AS m ON m.iyear = YEAR(h.dDate) AND m.iperiod = MONTH(h.dDate) AND ISNULL(m.bflag_ST, 0) = 1
  WHERE EXISTS (SELECT 1 FROM dbo.InvPosition AS p WHERE p.RdID = h.ID AND p.cvouchtype = N'{vt}')
  ORDER BY h.ID DESC"""


def closed_pick_sql() -> str:
    # 其他出库优先，其次采购入库。类型|单据 id。
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + x.kind + N'|' + CONVERT(varchar(20), x.id) AS v
FROM (
  SELECT 1 AS seq, a.kind, a.id FROM (
  {_closed_one("other_out", "09")}
  ) AS a
  UNION ALL
  SELECT 2 AS seq, b.kind, b.id FROM (
  {_closed_one("purchase_in", "01")}
  ) AS b
) AS x
ORDER BY x.seq;
"""


def stock_pos_clear_samples() -> list[tuple[str, str]]:
    return [
        ("posclear-ledger", ledger_sql("08", "100")),
        ("posclear-filled", filled_sql("09", "100")),
        ("posclear-head", head_sql("01", "100")),
        ("posclear-lines", line_ids_sql("08", "100")),
        ("posclear-closed-pick", closed_pick_sql()),
    ]
