"""生产订单计划字段、自定义项、子件附加字段和增删订单行用例（mo_fields）的回读 SQL。只读。

列名来自本模块的常量，id 只接受正整数（safe_id）再拼进 SQL。每行一条 ROW:，列之间用 | 分隔：
数值去掉末尾的 0，日期时间为 yyyy-MM-dd HH:mm:ss，空值为空串。
mo_fields_samples() 进样例 SQL（samples.sample_sql），供离线测试过 SQL 守卫。
"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id

HEAD_COLS = ("t:Define1", "d:Define4", "n:Define5", "n:Define7")
LINE_COLS = ("n:MoDId", "n:SortSeq", "t:InvCode", "n:Qty", "n:Status", "n:MrpQty", "n:LeadTime", "n:WIPType",
             "n:Define26", "n:Define34", "d:Define36", "t:Define22")
COMP_COLS = ("n:MoDId", "n:AllocateId", "n:SortSeq", "t:InvCode", "n:Qty", "n:WIPType", "t:LotNo", "t:Free1", "n:ComponentId",
             "t:AuxUnitCode", "n:ChangeRate", "n:AuxQty", "n:AuxBaseQtyN", "n:OpComponentId")


def _cell(alias: str, col: str) -> str:
    kind, name = col.split(":")
    ref = f"{alias}.{name}"
    if kind == "n":
        # 六位小数足够比较；float 列先转 decimal，不出现科学计数法。
        return f"ISNULL(CONVERT(varchar(40), CONVERT(decimal(28, 6), {ref})), N'')"
    if kind == "d":
        return f"ISNULL(CONVERT(varchar(19), {ref}, 120), N'')"
    return f"ISNULL(RTRIM({ref}), N'')"


def _rows(alias: str, cols: tuple[str, ...], frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + " + N'|' + ".join(_cell(alias, col) for col in cols) + " AS v\n" + frm + ";\n"


def head_sql(mo: int) -> str:
    return _rows("o", HEAD_COLS, f"FROM dbo.mom_order AS o WHERE o.MoId = {safe_id(str(mo))}")


def line_sql(mo: int) -> str:
    # LeadTime 在 mom_orderdetail；按行号排。
    return _rows("d", LINE_COLS, f"FROM dbo.mom_orderdetail AS d WHERE d.MoId = {safe_id(str(mo))} ORDER BY d.SortSeq")


def comp_sql(mo: int) -> str:
    return _rows("a", COMP_COLS, "FROM dbo.mom_moallocate AS a JOIN dbo.mom_orderdetail AS d ON d.MoDId = a.MoDId"
                 f" WHERE d.MoId = {safe_id(str(mo))} ORDER BY a.AllocateId")


def line_left_sql(line: int) -> str:
    """删掉的订单行（MoDId）在行、日程、子件表里剩下的行数。"""
    n = safe_id(str(line))
    parts = (f"(SELECT COUNT(*) FROM dbo.{table} AS x WHERE x.MoDId = {n})" for table in ("mom_orderdetail", "mom_morder", "mom_moallocate"))
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), " + " + ".join(parts) + ") AS v;\n"


def subs_left_sql(allocate_ids: list[int]) -> str:
    """这些子件（AllocateId）在替代料表里的行数。"""
    ids = ", ".join(safe_id(str(n)) for n in allocate_ids) or "0"
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v FROM dbo.mom_moallocatesub AS s WHERE s.AllocateId IN ({ids});\n"


def part_sql(part: int) -> str:
    """物料：存货|自由项 1。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + RTRIM(p.InvCode) + N'|' + ISNULL(RTRIM(p.Free1), N'') AS v FROM dbo.bas_part AS p WHERE p.PartId = {safe_id(str(part))};\n"


def mo_fields_samples() -> list[tuple[str, str]]:
    return [
        ("mo-fields-head", head_sql(1)), ("mo-fields-line", line_sql(1)), ("mo-fields-comp", comp_sql(1)),
        ("mo-fields-line-left", line_left_sql(1)), ("mo-fields-subs-left", subs_left_sql([1, 2])), ("mo-fields-part", part_sql(1)),
    ]
