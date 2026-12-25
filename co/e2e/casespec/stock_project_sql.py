"""出入库单表体项目、其他入出库红字（stock_project）的挑单与回读 SQL。返回 ROW:a|b|…，id 只接受正整数。"""

from __future__ import annotations

import re

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot

_TABLE = re.compile(r"[A-Za-z0-9_]{1,60}")
_VT = ("01", "08", "09", "10", "11", "32")


def _rd(vt: str) -> str:
    if vt not in _VT:
        raise ValueError("单据类别不合法")
    return "dbo.rdrecords" + vt


def project_classes_sql() -> str:
    """有自己项目档案表（带关闭标志）的大类：大类|档案表；借用存货档案的大类：大类|inventory。"""
    return """SET NOCOUNT ON;
SELECT TOP (20) N'ROW:' + f.citem_class + N'|' + LOWER(LTRIM(RTRIM(f.ctable))) AS v
FROM dbo.fitem AS f
WHERE f.citem_class NOT LIKE N'%[^0-9A-Za-z]%' AND (LTRIM(RTRIM(f.ctable)) = N'inventory'
  OR (COL_LENGTH(N'dbo.' + LTRIM(RTRIM(f.ctable)), N'citemcode') IS NOT NULL
      AND COL_LENGTH(N'dbo.' + LTRIM(RTRIM(f.ctable)), N'citemname') IS NOT NULL
      AND COL_LENGTH(N'dbo.' + LTRIM(RTRIM(f.ctable)), N'bclose') IS NOT NULL))
ORDER BY CASE WHEN f.citem_class = N'98' THEN 1 ELSE 0 END, f.citem_class;
"""


def projects_sql(table: str) -> str:
    """一个大类的项目：前两个未关闭的（O|编码）和一个已关闭的（C|编码）。"""
    if _TABLE.fullmatch(table) is None:
        raise ValueError("项目档案表名不合法")
    plain = "LEN(citemcode) > 0 AND citemcode NOT LIKE N'%[^0-9A-Za-z._-]%'"
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + x.flag + N'|' + x.code AS v FROM (
  SELECT * FROM (SELECT TOP (2) N'O' AS flag, citemcode AS code FROM dbo.{table}
    WHERE ISNULL(bclose, 0) = 0 AND ISNULL(citemname, N'') <> N'' AND {plain} ORDER BY citemcode) AS o
  UNION ALL
  SELECT * FROM (SELECT TOP (1) N'C' AS flag, citemcode AS code FROM dbo.{table}
    WHERE ISNULL(bclose, 0) = 1 AND {plain} ORDER BY citemcode) AS c) AS x
ORDER BY x.flag DESC, x.code;
"""


def lines_sql(vt: str, doc: int) -> str:
    """逐行：行主键|存货|数量|件数|金额|货位|大类|编码|名称是否齐全（N 没有项目，1 两个名称都有且大类名称与档案一致，0 不齐）。"""
    def num(col: str) -> str:
        return f"CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL({col}, 0)))"

    cells = " + N'|' + ".join((
        "CONVERT(varchar(20), b.AutoID)", "b.cInvCode", num("b.iQuantity"), num("b.iNum"), num("b.iPrice"),
        "ISNULL(b.cPosition, N'')", "ISNULL(b.cItem_class, N'')", "ISNULL(b.cItemCode, N'')",
        "CASE WHEN ISNULL(b.cItemCode, N'') = N'' AND ISNULL(b.cName, N'') = N'' AND ISNULL(b.cItemCName, N'') = N'' THEN N'N'"
        " WHEN ISNULL(b.cName, N'') <> N'' AND b.cItemCName = f.citem_name THEN N'1' ELSE N'0' END",
    ))
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + {cells} AS v
FROM {_rd(vt)} AS b LEFT JOIN dbo.fitem AS f ON f.citem_class = b.cItem_class
WHERE b.ID = {safe_id(str(doc))} ORDER BY b.AutoID;
"""


def level_sql(wh: str, inv: str, pos: str) -> str:
    """现存量 数量|件数|待出|待入，和该货位（没给时整仓）的货位结存。"""
    where = f"cWhCode = N'{safe_lot(wh)}' AND cInvCode = N'{safe_lot(inv)}'"
    at = f" AND cPosCode = N'{safe_lot(pos)}'" if pos else ""

    def total(col: str) -> str:
        return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(SUM(ISNULL({col}, 0)), 0)))"

    cols = " + N'|' + ".join(total(c) for c in ("iQuantity", "iNum", "fOutQuantity", "fInQuantity"))
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + (SELECT {cols} FROM dbo.CurrentStock WHERE {where}) + N'|'
  + (SELECT {total('iQuantity')} FROM dbo.InvPositionSum WHERE {where}{at}) AS v;
"""


def ledger_sql(vt: str, doc: int) -> str:
    """本单的货位台账：行数|数量合计。"""
    _rd(vt)
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL(SUM(iQuantity), 0))) AS v
FROM dbo.InvPosition WHERE RdID = {safe_id(str(doc))} AND cVouchType = N'{vt}';
"""


def styles_sql() -> str:
    """末级入库类别|末级出库类别|末级部门。"""
    def style(flag: int) -> str:
        return (f"(SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE ISNULL(bRdFlag, 0) = {flag} AND ISNULL(bRdEnd, 0) = 1"
                " ORDER BY cRdCode)")

    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + {style(1)} + N'|' + {style(0)} + N'|'
  + (SELECT TOP (1) cDepCode FROM dbo.Department WHERE ISNULL(bDepEnd, 0) = 1 ORDER BY cDepCode) AS v;
"""


_RED_TABLES = {"other_in": "rdrecords08", "other_out": "rdrecords09"}


def cost_sql(kind: str, doc: object) -> str:
    """单据首行的单价|金额。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + CONVERT(varchar(40), CONVERT(decimal(28, 6), iUnitCost)) + N'|'\n"
        "  + CONVERT(varchar(40), CONVERT(decimal(28, 6), iPrice)) AS v\n"
        f"FROM dbo.{_RED_TABLES[kind]} WHERE ID = {int(str(doc))} ORDER BY AutoID;"
    )


def negate_cost_sql(kind: str, doc: object) -> str:
    """把自建红字单据的单价改成负数，金额按数量 × 单价。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.{_RED_TABLES[kind]} SET iUnitCost = -3, iPrice = iQuantity * 3\n"
        f"WHERE ID = {int(str(doc))} AND iQuantity < 0;\n"
        "SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;"
    )


def stock_project_samples() -> list[tuple[str, str]]:
    return [
        ("stock_red_cost", cost_sql("other_in", 1)),
        ("stock_red_cost_negate", negate_cost_sql("other_out", 1)),
        ("stock-project-classes", project_classes_sql()),
        ("stock-project-items", projects_sql("fitemss00")),
        ("stock-project-lines", lines_sql("09", 100)),
        ("stock-project-level", level_sql("W01", "I0001", "P01")),
        ("stock-project-ledger", ledger_sql("09", 100)),
        ("stock-project-styles", styles_sql()),
    ]
