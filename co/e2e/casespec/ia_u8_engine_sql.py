"""非五项设置存货核算 U8 组件用例（ia_u8_engine）的挑数、临时改选项与回读 SQL。
只针对测试账套单库，标识符均为常量，拼入的年度、期间、仓库编码、计价方式和选项值全部校验白名单。

ia_u8_engine_samples() 进样例 SQL（samples.sample_sql），供离线测试过 SQL 守卫。
"""

from __future__ import annotations

import re

_CODE = re.compile(r"^[A-Za-z0-9_-]{1,20}\Z")
_STYLES = frozenset(("", "全月平均法", "移动平均法", "先进先出法"))
_VALUE_STYLES = frozenset(("按仓库核算", "按存货核算"))
_ESTIMATES = frozenset(("单到回冲", "月初回冲"))
_SALE_TYPES = frozenset(("发出商品", "销售出库单", "销售发票"))

# 挑第一个未结存货核算的干净月份（上期已结或第 1 期、本月无 IA_Subsidiary 行）。
_OPEN_MONTH = (
    "SET NOCOUNT ON;\n"
    "SELECT TOP (1) N'ROW:' + CONVERT(nvarchar(6), g.iyear) + N'|' + CONVERT(nvarchar(4), g.iperiod)\n"
    "  + N'|' + CONVERT(nvarchar(1), ISNULL((SELECT TOP 1 CONVERT(int, ISNULL(z.bflag_IA, 0))"
    " FROM dbo.GL_mend z WHERE z.iyear = g.iyear AND z.iperiod = 0), 0)) AS v\n"
    "FROM dbo.GL_mend g\n"
    "WHERE g.iperiod BETWEEN 1 AND 12 AND ISNULL(g.bflag_IA, 0) = 0\n"
    "  AND (g.iperiod = 1 OR EXISTS (SELECT 1 FROM dbo.GL_mend p WHERE p.iyear = g.iyear"
    " AND p.iperiod = g.iperiod - 1 AND ISNULL(p.bflag_IA, 0) = 1))\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.IA_Subsidiary d WHERE d.iYear = g.iyear AND d.iMonth = g.iperiod)\n"
    "ORDER BY g.iyear, g.iperiod;\n"
)

# 挑可用于非五项结账测试的最后一个已结空月（IA_Subsidiary/IA_Summary/库存单据均为 0 且下期未结账）。
_CLOSED_EMPTY_MONTH = (
    "SET NOCOUNT ON;\n"
    "SELECT TOP (1) N'ROW:' + CONVERT(nvarchar(6), g.iyear) + N'|' + CONVERT(nvarchar(4), g.iperiod)\n"
    "  + N'|' + CONVERT(nvarchar(1), ISNULL((SELECT TOP 1 CONVERT(int, ISNULL(z.bflag_IA, 0))"
    " FROM dbo.GL_mend z WHERE z.iyear = g.iyear AND z.iperiod = 0), 0)) AS v\n"
    "FROM dbo.GL_mend g\n"
    "WHERE g.iperiod BETWEEN 1 AND 11 AND ISNULL(g.bflag_IA, 0) = 1\n"
    "  AND EXISTS (SELECT 1 FROM dbo.GL_mend n WHERE n.iyear = g.iyear AND n.iperiod = g.iperiod + 1"
    " AND ISNULL(n.bflag_IA, 0) = 0)\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.IA_Subsidiary d WHERE d.iYear = g.iyear AND d.iMonth = g.iperiod)\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.IA_Summary s WHERE s.iYear = g.iyear AND s.iMonth = g.iperiod)\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.rdrecord01 r WHERE r.dDate >= DATEFROMPARTS(g.iyear, g.iperiod, 1)"
    " AND r.dDate < DATEADD(month, 1, DATEFROMPARTS(g.iyear, g.iperiod, 1)))\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.rdrecord08 r WHERE r.dDate >= DATEFROMPARTS(g.iyear, g.iperiod, 1)"
    " AND r.dDate < DATEADD(month, 1, DATEFROMPARTS(g.iyear, g.iperiod, 1)))\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.rdrecord09 r WHERE r.dDate >= DATEFROMPARTS(g.iyear, g.iperiod, 1)"
    " AND r.dDate < DATEADD(month, 1, DATEFROMPARTS(g.iyear, g.iperiod, 1)))\n"
    "ORDER BY g.iyear DESC, g.iperiod DESC;\n"
)

# 挑一个非货位全月平均法仓库、三个干净存货（前两个用于造 priced 入出库，第三个用于无成本预检）与收发末级类别。
_PICK_WH = (
    "SET NOCOUNT ON;\n"
    "DECLARE @s date = DATEFROMPARTS({y}, {m}, 1);\n"
    "DECLARE @e date = DATEADD(month, 1, @s);\n"
    "WITH wh AS (\n"
    "  SELECT TOP (1) LTRIM(RTRIM(cWhCode)) cWhCode, ISNULL(cWhValueStyle, N'全月平均法') style\n"
    "  FROM dbo.Warehouse\n"
    "  WHERE dWhEndDate IS NULL AND ISNULL(bWhPos, 0) = 0 AND ISNULL(cWhValueStyle, N'全月平均法') = N'全月平均法'\n"
    "  ORDER BY cWhCode\n"
    "), clean_inv AS (\n"
    "  SELECT LTRIM(RTRIM(i.cInvCode)) cInvCode, ROW_NUMBER() OVER (ORDER BY i.cInvCode) rn\n"
    "  FROM dbo.Inventory i\n"
    "  WHERE i.dEDate IS NULL AND ISNULL(i.bService, 0) = 0 AND ISNULL(i.bInvBatch, 0) = 0\n"
    "    AND ISNULL(i.bCheckBatch, 0) = 0 AND ISNULL(i.bTrack, 0) = 0 AND ISNULL(i.bSerial, 0) = 0\n"
    "    AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0\n"
    "), uncosted AS (\n"
    "  SELECT TOP (1) c.cInvCode\n"
    "  FROM clean_inv c INNER JOIN dbo.Inventory i ON i.cInvCode = c.cInvCode CROSS JOIN wh\n"
    "  WHERE c.rn > 2 AND ISNULL(i.iInvRCost, 0) = 0 AND ISNULL(i.iInvSPrice, 0) = 0\n"
    "    AND NOT EXISTS (SELECT 1 FROM dbo.IA_Summary s WHERE s.cWhCode = wh.cWhCode AND s.cInvCode = c.cInvCode AND ISNULL(s.iMoney, 0) <> 0)\n"
    "    AND NOT EXISTS (SELECT 1 FROM dbo.IA_Subsidiary d WHERE d.cWhCode = wh.cWhCode AND d.cInvCode = c.cInvCode)\n"
    "    AND NOT EXISTS (SELECT 1 FROM dbo.rdrecord01 a INNER JOIN dbo.rdrecords01 b ON a.id = b.id\n"
    "        WHERE a.cWhCode = wh.cWhCode AND b.cInvCode = c.cInvCode AND a.dDate >= @s AND a.dDate < @e)\n"
    "    AND NOT EXISTS (SELECT 1 FROM dbo.rdrecord08 a INNER JOIN dbo.rdrecords08 b ON a.id = b.id\n"
    "        WHERE a.cWhCode = wh.cWhCode AND b.cInvCode = c.cInvCode AND a.dDate >= @s AND a.dDate < @e)\n"
    "  ORDER BY c.cInvCode\n"
    ")\n"
    "SELECT TOP (1) N'ROW:' + wh.cWhCode + N'|' + wh.style + N'|'\n"
    "  + a.cInvCode + N'|' + b.cInvCode + N'|' + ISNULL(u.cInvCode, N'') + N'|'\n"
    "  + LTRIM(RTRIM(ri.cRdCode)) + N'|' + LTRIM(RTRIM(ro.cRdCode)) AS v\n"
    "FROM wh\n"
    "INNER JOIN clean_inv a ON a.rn = 1\n"
    "INNER JOIN clean_inv b ON b.rn = 2\n"
    "LEFT JOIN uncosted u ON 1 = 1\n"
    "CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 1 AND bRdEnd = 1 ORDER BY cRdCode) ri\n"
    "CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 0 AND bRdEnd = 1 ORDER BY cRdCode) ro;\n"
)

# 挑任意一个当前为全月平均法的仓库与当前销售成本核算方式、暂估方式（供非五项拒绝用例临时改选项用）。
_PICK_ANY_WH = (
    "SET NOCOUNT ON;\n"
    "SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(w.cWhCode)) + N'|' + ISNULL(w.cWhValueStyle, N'全月平均法')\n"
    "  + N'|' + ISNULL((SELECT TOP 1 ISNULL(cValue, cDefault) FROM dbo.AccInformation"
    " WHERE cSysID = N'IA' AND cName = N'bSaleType'), N'发出商品')\n"
    "  + N'|' + ISNULL((SELECT TOP 1 ISNULL(cValue, cDefault) FROM dbo.AccInformation"
    " WHERE cSysID = N'IA' AND cName = N'cEstimate'), N'单到回冲') AS v\n"
    "FROM dbo.Warehouse w\n"
    "WHERE ISNULL(w.cWhValueStyle, N'全月平均法') = N'全月平均法'\n"
    "ORDER BY w.cWhCode;\n"
)

# 一行：该仓本月 IA_ValuationAss 行数|IA_AutoAccountVouch 剩余行数|ca_tmpresult2 剩余行数。
_VAL_ASS = (
    "SET NOCOUNT ON;\n"
    "DECLARE @s date = DATEFROMPARTS({y}, {m}, 1);\n"
    "DECLARE @e date = DATEADD(month, 1, @s);\n"
    "SELECT N'ROW:'\n"
    "  + CONVERT(nvarchar(12), (SELECT COUNT(*) FROM dbo.IA_ValuationAss v WHERE v.cWhCode = N'{wh}'\n"
    "      AND ((v.dIKeepDate >= @s AND v.dIKeepDate < @e) OR (v.dOKeepDate >= @s AND v.dOKeepDate < @e))))\n"
    "  + N'|' + CONVERT(nvarchar(12), (SELECT COUNT(*) FROM dbo.IA_AutoAccountVouch))\n"
    "  + N'|' + CONVERT(nvarchar(12), (SELECT COUNT(*) FROM dbo.ca_tmpresult2)) AS v;\n"
)

# 清理用例在该仓该月写入的 IA_ValuationAss 行（恢复全月平均法后由 unpost 还原其余表）。
_DEL_VAL_ASS = (
    "SET NOCOUNT ON;\n"
    "DECLARE @s date = DATEFROMPARTS({y}, {m}, 1);\n"
    "DECLARE @e date = DATEADD(month, 1, @s);\n"
    "DELETE FROM dbo.IA_ValuationAss WHERE cWhCode = N'{wh}'\n"
    "  AND ((dIKeepDate >= @s AND dIKeepDate < @e) OR (dOKeepDate >= @s AND dOKeepDate < @e));\n"
)

# 清理空月恢复记账后残留的 IA_Summary 行（仅在用例前该月 IA_Summary=0 且恢复后 IA_Subsidiary=0 时调用，确保重结与快照一致）。
_DEL_ZERO_SUM = (
    "SET NOCOUNT ON;\n"
    "DELETE FROM dbo.IA_Summary WHERE iYear = {y} AND iMonth = {m}\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.IA_Subsidiary d WHERE d.iYear = {y} AND d.iMonth = {m});\n"
)

# 查询一张其他入库单已记账行数（验证 on_uncosted=skip 时被跳过单据保持未记账）。
_RD08_POSTED = (
    "SET NOCOUNT ON;\n"
    "SELECT N'ROW:' + CONVERT(nvarchar(12), COUNT(*)) AS v\n"
    "FROM dbo.rdrecords08 WHERE ID = {doc_id} AND ISNULL(cbaccounter, N'') <> N'';\n"
)


def _check_ym(year: int, month: int) -> None:
    if type(year) is not int or type(month) is not int or not 1000 <= year <= 9999 or not 1 <= month <= 12:
        raise ValueError("年度、月份不对")


def _check_wh(wh: str) -> str:
    code = (wh or "").strip()
    if _CODE.fullmatch(code) is None:
        raise ValueError(f"仓库编码不合法：{wh!r}")
    return code


def pick_open_month_sql() -> str:
    return _OPEN_MONTH


def pick_closed_empty_month_sql() -> str:
    return _CLOSED_EMPTY_MONTH


def pick_wh_items_sql(year: int, month: int) -> str:
    _check_ym(year, month)
    return _PICK_WH.format(y=year, m=month)


def pick_any_wh_sql() -> str:
    return _PICK_ANY_WH


def set_wh_style_sql(wh: str, style: str) -> str:
    code = _check_wh(wh)
    if style not in _STYLES:
        raise ValueError(f"计价方式不在白名单：{style!r}")
    return f"SET NOCOUNT ON;\nUPDATE dbo.Warehouse SET cWhValueStyle = N'{style}' WHERE cWhCode = N'{code}';\n"


def set_value_style_sql(value_style: str) -> str:
    if value_style not in _VALUE_STYLES:
        raise ValueError(f"存货核算方式不在白名单：{value_style!r}")
    return f"SET NOCOUNT ON;\nUPDATE dbo.AccInformation SET cValue = N'{value_style}' WHERE cSysID = N'IA' AND cName = N'cValueStyle';\n"


def set_estimate_sql(estimate: str) -> str:
    if estimate not in _ESTIMATES:
        raise ValueError(f"暂估方式不在白名单：{estimate!r}")
    return f"SET NOCOUNT ON;\nUPDATE dbo.AccInformation SET cValue = N'{estimate}' WHERE cSysID = N'IA' AND cName = N'cEstimate';\n"


def set_sale_type_sql(sale_type: str) -> str:
    if sale_type not in _SALE_TYPES:
        raise ValueError(f"销售成本核算方式不在白名单：{sale_type!r}")
    return f"SET NOCOUNT ON;\nUPDATE dbo.AccInformation SET cValue = N'{sale_type}' WHERE cSysID = N'IA' AND cName = N'bSaleType';\n"


def set_ia_p0_sql(year: int, flag: int) -> str:
    if type(year) is not int or not 1000 <= year <= 9999 or type(flag) is not int or flag not in (0, 1):
        raise ValueError("年度或标志不对")
    return f"SET NOCOUNT ON;\nUPDATE dbo.GL_mend SET bflag_IA = {flag} WHERE iyear = {year} AND iperiod = 0;\n"


def val_ass_sql(wh: str, year: int, month: int) -> str:
    code = _check_wh(wh)
    _check_ym(year, month)
    return _VAL_ASS.format(wh=code, y=year, m=month)


def delete_val_ass_sql(wh: str, year: int, month: int) -> str:
    code = _check_wh(wh)
    _check_ym(year, month)
    return _DEL_VAL_ASS.format(wh=code, y=year, m=month)


def delete_zero_summary_sql(year: int, month: int) -> str:
    _check_ym(year, month)
    return _DEL_ZERO_SUM.format(y=year, m=month)


def rd08_posted_sql(doc_id: int) -> str:
    if type(doc_id) is not int or not 1 <= doc_id <= 2147483647:
        raise ValueError("单据主键不对")
    return _RD08_POSTED.format(doc_id=doc_id)


def ia_u8_engine_samples() -> list[tuple[str, str]]:
    # 只登记只读挑单 SQL；改选项、删行的写 SQL 不进样例（样例要求 ROW: 输出）。
    return [
        ("ia-u8-open-month", pick_open_month_sql()),
        ("ia-u8-closed-empty-month", pick_closed_empty_month_sql()),
        ("ia-u8-pick-wh", pick_wh_items_sql(2026, 10)),
        ("ia-u8-pick-any-wh", pick_any_wh_sql()),
        ("ia-u8-val-ass", val_ass_sql("06", 2026, 10)),
        ("ia-u8-rd08-posted", rd08_posted_sql(1000000052)),
    ]
