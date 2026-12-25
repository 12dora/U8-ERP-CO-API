"""替代 BOM、自由项、辅计量和分段损耗用例（bom_alt）的回读与夹具 SQL。

夹具只动本用例自建的存货和未审核的清单：free_seed_sql 给自建存货加带自由项的物料，scrap_seed_sql 给一行子件加分段损耗。
两处主键都取现有最小值减 1，不占 U8 往上发号的主键。编码走 safe_lot，id 走 safe_id，行号走 safe_seq，再拼进 SQL。
"""

from __future__ import annotations

from co.e2e.casespec.bom_qty_sql import safe_seq
from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot

_COPIED = (
    "SafeQty, MinQty, MulQty, FixQty, bVirtual, LLC, fBasMaxSupply, iSurenessType, iDateType, iDateSum,"
    " iDynamicSurenessType, iBestrowSum, iPercentumSum, RoundingFactor, FreeStockFlag, bFreeStop"
)
_FREES = ", ".join(f"Free{n}" for n in range(2, 11))


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(expr: str) -> str:
    return f"ISNULL(CONVERT(varchar(40), {expr}), N'')"


def _text(expr: str) -> str:
    return f"ISNULL(RTRIM({expr}), N'')"


def _day(expr: str) -> str:
    return f"ISNULL(CONVERT(varchar(10), {expr}, 23), N'')"


def _join(*cols: str) -> str:
    return " + N'|' + ".join(cols)


def head_sql(bom: str) -> str:
    """清单类型|替代标识|标识说明|版本号|版本生效日期|状态|子件行数（空值为空串）。"""
    doc = safe_id(bom)
    count = f"CONVERT(varchar(10), (SELECT COUNT(*) FROM dbo.bom_opcomponent AS c WHERE c.BomId = {doc}))"
    cols = _join(_num("b.BomType"), _text("b.IdentCode"), _text("b.IdentDesc"), _num("b.Version"), _day("b.VersionEffDate"),
                 _num("b.Status"), count)
    return _one(cols, f"FROM dbo.bom_bom AS b WHERE b.BomId = {doc}")


def standard_sql(inv: str) -> str:
    """母件的标准 BOM，每个版本一行：BomId|版本号|状态|失效日期。"""
    cols = _join(_num("b.BomId"), _num("b.Version"), _num("b.Status"), _day("b.VersionEndDate"))
    return _one(cols, "FROM dbo.bom_bom AS b JOIN dbo.bom_parent AS p ON p.BomId = b.BomId"
                " JOIN dbo.bas_part AS bp ON bp.PartId = p.ParentId"
                f" WHERE b.BomType = 1 AND bp.InvCode = N'{safe_lot(inv)}' ORDER BY b.BomId")


def alternates_sql(inv: str) -> str:
    """母件的替代 BOM 张数。"""
    return _one("CONVERT(varchar(10), COUNT(*))",
                "FROM dbo.bom_bom AS b JOIN dbo.bom_parent AS p ON p.BomId = b.BomId"
                f" JOIN dbo.bas_part AS bp ON bp.PartId = p.ParentId WHERE b.BomType = 2 AND bp.InvCode = N'{safe_lot(inv)}'")


def parts_sql(bom: str) -> str:
    """清单里的物料，一行一个：母件 P、子件 C、替代料 S|行号|存货|自由项 1。"""
    doc = safe_id(bom)
    cols = _join("x.kind", "CONVERT(varchar(10), x.seq)", "RTRIM(bp.InvCode)", "RTRIM(bp.Free1)")
    return _one(cols, f"""FROM (SELECT 'P' AS kind, 0 AS seq, p.ParentId AS part FROM dbo.bom_parent AS p WHERE p.BomId = {doc}
  UNION ALL SELECT 'C', c.SortSeq, c.ComponentId FROM dbo.bom_opcomponent AS c WHERE c.BomId = {doc}
  UNION ALL SELECT 'S', c.SortSeq, s.PartId FROM dbo.bom_opcomponentsub AS s
    JOIN dbo.bom_opcomponent AS c ON c.OpComponentId = s.OpComponentId WHERE c.BomId = {doc}) AS x
JOIN dbo.bas_part AS bp ON bp.PartId = x.part ORDER BY x.seq, x.kind, bp.InvCode, bp.Free1""")


def scrap_sql(bom: str) -> str:
    """分段损耗，一行一段：行号|起始量|终止量|损耗率|缺省标志。"""
    cols = _join("CONVERT(varchar(10), c.SortSeq)", _num("x.FromQty"), _num("x.ToQty"), _num("x.CompScrap"),
                 _num("x.DefaultFlag"))
    return _one(cols, "FROM dbo.bom_opcomponentscrap AS x JOIN dbo.bom_opcomponent AS c ON c.OpComponentId = x.OpComponentId"
                f" WHERE c.BomId = {safe_id(bom)} ORDER BY c.SortSeq, x.ToQty")


def scrap_orphans_sql() -> str:
    """子件行已不在的分段损耗行数。"""
    return _one("CONVERT(varchar(10), COUNT(*))", "FROM dbo.bom_opcomponentscrap AS x WHERE NOT EXISTS"
                " (SELECT 1 FROM dbo.bom_opcomponent AS c WHERE c.OpComponentId = x.OpComponentId)")


def scrap_seed_sql(bom: str, seq: int) -> str:
    """本用例新建、未审核的清单：行 seq 加分段损耗，存法同 U8 客户端：0 到 100 为 2%（缺省段）、100 到 500 为 1%，
    最后一行是 U8 保存时自动补的收尾段（终止量取最大值，损耗率同上一段）。返回加的行数。"""
    doc = safe_id(bom)
    return f"""SET NOCOUNT ON;
INSERT INTO dbo.bom_opcomponentscrap (OpComponentScrapId, OpComponentId, SortSeq, FromQty, ToQty, CompScrap, DefaultFlag)
SELECT (SELECT ISNULL(MIN(m.OpComponentScrapId), 1000) FROM dbo.bom_opcomponentscrap AS m) - v.n, c.OpComponentId, v.n * 10,
  v.f, v.t, v.s, v.d
FROM dbo.bom_opcomponent AS c JOIN dbo.bom_bom AS b ON b.BomId = c.BomId AND b.Status = 1
CROSS JOIN (VALUES (1, 0, 100, 2, 1), (2, 100, 500, 1, 0),
  (3, 500, 999999999999999999999.999999, 1, 0)) AS v(n, f, t, s, d)
WHERE c.BomId = {doc} AND c.SortSeq = {safe_seq(seq)};
SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;
"""


def free_seed_sql(inv: str, value: str) -> str:
    """自建存货加一个自由项 1 = value 的物料，其余列照不带自由项的物料。返回加的行数。"""
    return f"""SET NOCOUNT ON;
INSERT INTO dbo.bas_part (PartId, InvCode, Free1, {_FREES}, {_COPIED})
SELECT (SELECT MIN(m.PartId) FROM dbo.bas_part AS m) - 1, p.InvCode, N'{safe_lot(value)}', {_FREES}, {_COPIED}
FROM dbo.bas_part AS p WHERE p.InvCode = N'{safe_lot(inv)}' AND p.Free1 = N'';
SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;
"""


def free_drop_sql(inv: str) -> str:
    """删掉 free_seed_sql 加的物料。返回删掉的行数。"""
    return (f"SET NOCOUNT ON;\nDELETE FROM dbo.bas_part WHERE InvCode = N'{safe_lot(inv)}' AND Free1 <> N'';\n"
            "SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;\n")


def order_bom_sql(mo: str) -> str:
    """生产订单第一行的清单类型|BomId。"""
    return _one(_join(_num("d.BomType"), _num("d.BomId")), f"FROM dbo.mom_orderdetail AS d WHERE d.MoId = {safe_id(mo)}")


def gone_sql(bom: str) -> str:
    """删除后这个 BomId 在清单、母件、子件三张表里的行数合计。"""
    doc = safe_id(bom)
    expr = "CONVERT(varchar(20), " + " + ".join(
        f"(SELECT COUNT(*) FROM dbo.{table} AS x WHERE x.BomId = {doc})" for table in ("bom_bom", "bom_parent", "bom_opcomponent")
    ) + ")"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v;\n"


def bom_alt_samples() -> list[tuple[str, str]]:
    return [
        ("boma-head", head_sql("100")),
        ("boma-standard", standard_sql("P001")),
        ("boma-alternates", alternates_sql("P001")),
        ("boma-parts", parts_sql("100")),
        ("boma-scrap", scrap_sql("100")),
        ("boma-scrap-orphans", scrap_orphans_sql()),
        ("boma-scrap-seed", scrap_seed_sql("100", 20)),
        ("boma-free-seed", free_seed_sql("P001", "A")),
        ("boma-free-drop", free_drop_sql("P001")),
        ("boma-order", order_bom_sql("100")),
        ("boma-gone", gone_sql("100")),
    ]
