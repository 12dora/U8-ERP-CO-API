"""调拨、形态转换、组装拆卸、盘点行上货位用例（stock_bins）的挑单与回读 SQL。

除 adjust_seed_sql 外只读；标识符是常量，编码经 safe_lot、id 经 safe_id 核对后再拼进 SQL。
"""

from __future__ import annotations

from co.e2e.casespec.stock_binned_sql import bin_base_sql
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot

_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"
# 单据类型 → 表头表、表体表。
_TABLES = {
    "transfer": ("TransVouch", "TransVouchs"),
    "transfer_request": ("ST_AppTransVouch", "ST_AppTransVouchs"),
    "shape_change": ("AssemVouch", "AssemVouchs"),
    "assembly": ("AssemVouch", "AssemVouchs"),
    "disassembly": ("AssemVouch", "AssemVouchs"),
    "stock_check": ("CheckVouch", "CheckVouchs"),
    "other_in": ("RdRecord08", "rdrecords08"),
    "other_out": ("RdRecord09", "rdrecords09"),
}
_COLUMNS = frozenset((
    "coutposcode", "cinposcode", "cOPosCode", "cIPosCode", "cPosition", "iCVQuantity", "iAdInQuantity", "iAdOutQuantity",
    "dMadeDate", "dDisDate", "dVDate", "cMassUnit",
))


def _two_ends(alias: str, wh: str) -> str:
    # 一个仓库的最小、最大末级货位（不同）。
    return f"""CROSS APPLY (
  SELECT MIN(q.cPosCode) AS a, MAX(q.cPosCode) AS b FROM dbo.Position AS q
  WHERE q.cWhCode = {wh} AND q.bPosEnd = 1 AND LTRIM(RTRIM(q.cPosCode)) {_SAFE}
  HAVING MIN(q.cPosCode) <> MAX(q.cPosCode)
) AS {alias}"""


def transfer_bins_pick_sql() -> str:
    """调出仓|有结存的末级货位|存货|调入仓（另一货位仓）|调入仓两个末级货位|调出、调入收发类别|部门（取最近一张调拨单）。"""
    extra = f"""CROSS APPLY (
  SELECT TOP (1) x.cWhCode, e.a, e.b FROM dbo.Warehouse AS x
  {_two_ends("e", "x.cWhCode")}
  WHERE x.bWhPos = 1 AND ISNULL(x.bFreeze, 0) = 0 AND x.cWhCode <> w.cWhCode AND LTRIM(RTRIM(x.cWhCode)) {_SAFE}
  ORDER BY x.cWhCode
) AS t
CROSS APPLY (
  SELECT TOP (1) v.cORdCode, v.cIRdCode, ISNULL(NULLIF(v.cODepCode, N''), v.cIDepCode) AS dep FROM dbo.TransVouch AS v
  WHERE ISNULL(v.cORdCode, N'') <> N'' AND ISNULL(v.cIRdCode, N'') <> N''
  ORDER BY v.ID DESC
) AS r"""
    names = ("w.cWhCode", "p.cPosCode", "i.cInvCode", "t.cWhCode", "t.a", "t.b", "r.cORdCode", "r.cIRdCode", "ISNULL(r.dep, N'')")
    return _pick(names, extra)


def assem_bins_pick_sql() -> str:
    """货位仓|有结存的末级货位|存货|另一普通存货|该仓另一末级货位|调出、调入收发类别|部门（取最近一张其他出库、其他入库单）。"""
    extra = f"""CROSS APPLY (
  SELECT TOP (1) q.cPosCode FROM dbo.Position AS q
  WHERE q.cWhCode = w.cWhCode AND q.bPosEnd = 1 AND q.cPosCode <> p.cPosCode AND LTRIM(RTRIM(q.cPosCode)) {_SAFE}
  ORDER BY q.cPosCode
) AS z
CROSS APPLY (
  SELECT TOP (1) o.cInvCode FROM dbo.Inventory AS o
  WHERE o.cInvCode <> i.cInvCode AND ISNULL(o.bInvBatch, 0) = 0 AND ISNULL(o.bInvQuality, 0) = 0
    AND ISNULL(o.bSerial, 0) = 0 AND ISNULL(o.bService, 0) = 0 AND ISNULL(o.iGroupType, 0) = 0 AND o.dEDate IS NULL
    AND LTRIM(RTRIM(o.cInvCode)) {_SAFE}
    AND EXISTS (SELECT 1 FROM dbo.InvPositionSum AS s WHERE s.cInvCode = o.cInvCode AND s.cWhCode = w.cWhCode)
  ORDER BY o.cInvCode
) AS n
CROSS APPLY (
  SELECT TOP (1) h.cRdCode, h.cDepCode FROM dbo.RdRecord09 AS h JOIN dbo.Rd_Style AS s ON s.cRdCode = h.cRdCode
  WHERE s.bRdFlag = 0 AND s.bRdEnd = 1 AND ISNULL(h.cDepCode, N'') <> N'' ORDER BY h.ID DESC
) AS ro
CROSS APPLY (
  SELECT TOP (1) h.cRdCode FROM dbo.RdRecord08 AS h JOIN dbo.Rd_Style AS s ON s.cRdCode = h.cRdCode
  WHERE s.bRdFlag = 1 AND s.bRdEnd = 1 ORDER BY h.ID DESC
) AS ri"""
    names = ("w.cWhCode", "p.cPosCode", "i.cInvCode", "n.cInvCode", "z.cPosCode", "ro.cRdCode", "ri.cRdCode", "ro.cDepCode")
    return _pick(names, extra)


def _pick(names: tuple[str, ...], extra: str) -> str:
    cols = " + N'|' + ".join(f"LTRIM(RTRIM({name}))" for name in names)
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {cols} AS v
{bin_base_sql(extra)}
ORDER BY w.cWhCode, p.cPosCode, i.cInvCode;
"""


def _tables(kind: str) -> tuple[str, str]:
    if kind not in _TABLES:
        raise ValueError("单据类型不合法")
    return _TABLES[kind]


def line_ids_sql(kind: str, doc: int) -> str:
    """表体行主键，按升序，一行一个。"""
    body = _tables(kind)[1]
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) AS v FROM dbo.{body} AS b WHERE b.ID = {safe_id(str(doc))} ORDER BY b.AutoID;
"""


def line_cols_sql(kind: str, line: int, *cols: str) -> str:
    """一行表体的几列，按 | 连接；数量按数、日期按 yyyy-mm-dd 输出。"""
    parts = []
    for col in cols:
        if col not in _COLUMNS:
            raise ValueError("列名不合法")
        style = "CONVERT(varchar(10), b.{0}, 23)" if col.startswith("d") else "CONVERT(nvarchar(60), b.{0})"
        parts.append("ISNULL(" + style.format(col) + ", N'')")
    body = _tables(kind)[1]
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + {" + N'|' + ".join(parts)} AS v FROM dbo.{body} AS b WHERE b.AutoID = {safe_id(str(line))};
"""


def ledger_sql(kind: str, doc: int) -> str:
    """调拨单、其他出入库单的货位台账，一条一行：仓库|货位|存货|数量|方向，按行主键排序。"""
    vt = {"other_in": "08", "other_out": "09", "transfer": "12"}[kind]
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + LTRIM(RTRIM(p.cWhCode)) + N'|' + LTRIM(RTRIM(p.cPosCode)) + N'|' + LTRIM(RTRIM(p.cInvCode)) + N'|'
  + CONVERT(varchar(40), CONVERT(decimal(26, 2), p.iQuantity)) + N'|' + CONVERT(varchar(1), p.bRdFlag) AS v
FROM dbo.InvPosition AS p WHERE p.RdID = {safe_id(str(doc))} AND p.cvouchtype = N'{vt}' ORDER BY p.RdsID;
"""


def open_check_sql(wh: str) -> str:
    """该仓库未审核的盘点单张数。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) AS v FROM dbo.CheckVouch
WHERE cWhCode = N'{safe_lot(wh)}' AND ISNULL(LTRIM(RTRIM(cAccounter)), N'') = N'';
"""


def adjust_seed_sql(line: int) -> str:
    """给一行盘点明细写调整入库数量 5（桥和 U8 组件都不写这一列，修改时换盘点对象应清零）；一行：<改动行数>。"""
    return f"""SET NOCOUNT ON;
UPDATE dbo.CheckVouchs SET iAdInQuantity = 5 WHERE AutoID = {safe_id(str(line))};
SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;
"""


def stock_bins_samples() -> list[tuple[str, str]]:
    return [
        ("bins-transfer-pick", transfer_bins_pick_sql()),
        ("bins-assem-pick", assem_bins_pick_sql()),
        ("bins-lines", line_ids_sql("transfer", 100)),
        ("bins-line-cols", line_cols_sql("transfer", 100, "coutposcode", "cinposcode", "dMadeDate")),
        ("bins-ledger", ledger_sql("other_out", 100)),
        ("bins-open-check", open_check_sql("01")),
        ("bins-adjust-seed", adjust_seed_sql(100)),
    ]
