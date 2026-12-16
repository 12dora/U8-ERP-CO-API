"""库存期初结存单用例（stock_opening）的状态和挑数 SQL。只读；标识符是常量，没有拼进去的值。

stock_opening_samples() 进样例 SQL（samples.sample_sql），供离线测试过 SQL 守卫。
"""

from __future__ import annotations

_YMD = "N'[12][0-9][0-9][0-9]-[01][0-9]-[0-3][0-9]'"
_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"
_YEAR = "CASE WHEN s.v LIKE " + _YMD + " THEN CONVERT(int, LEFT(s.v, 4)) END"

# 一行：库存启用日期（AccInformation 的 dSTStartDate，取前 10 个字符）|启用年度起有没有库存已月结的月份（GL_mend
# iperiod > 0 且 bflag_ST=1，0 / 1）|存货核算是否已期初记账（启用年度第 0 期 bflag_IA=1，同桥 StockOpening.GuardIa）
# |期初结存单张数（rdrecord34，类型 34）。没有启用日期时第一段为空。
_STATE = (
    "SET NOCOUNT ON;\n"
    "SELECT N'ROW:' + ISNULL(s.v, N'')"
    " + N'|' + CASE WHEN EXISTS (SELECT 1 FROM dbo.GL_mend AS m WHERE m.iperiod > 0 AND ISNULL(m.bflag_ST, 0) = 1"
    " AND m.iyear >= " + _YEAR + ") THEN N'1' ELSE N'0' END"
    " + N'|' + CASE WHEN EXISTS (SELECT 1 FROM dbo.GL_mend AS m WHERE m.iperiod = 0 AND ISNULL(m.bflag_IA, 0) = 1"
    " AND m.iyear = " + _YEAR + ") THEN N'1' ELSE N'0' END"
    " + N'|' + CONVERT(nvarchar(12), (SELECT COUNT(*) FROM dbo.rdrecord34 AS r WHERE r.cVouchType = N'34')) AS v\n"
    "FROM (SELECT MAX(LEFT(LTRIM(CONVERT(nvarchar(40), cValue)), 10)) AS v FROM dbo.AccInformation"
    " WHERE cSysID = N'ST' AND cName = N'dSTStartDate') AS s;\n"
)

# 一行：仓库编码|存货编码。未停用、不管货位的仓库；未停用、不是应税劳务、不管批次和保质期、单计量的存货
# （期初单只给仓库、存货、数量就能导入）。挑不到时没有行。
_PICK = (
    "SET NOCOUNT ON;\n"
    "SELECT TOP (1) N'ROW:' + w.code + N'|' + i.code AS v\n"
    "FROM (\n"
    "  SELECT TOP (1) LTRIM(RTRIM(h.cWhCode)) AS code FROM dbo.Warehouse AS h\n"
    "  WHERE h.dWhEndDate IS NULL AND ISNULL(h.bWhPos, 0) = 0 AND LTRIM(RTRIM(h.cWhCode)) " + _SAFE + "\n"
    "  ORDER BY h.cWhCode\n"
    ") AS w\n"
    "CROSS JOIN (\n"
    "  SELECT TOP (1) LTRIM(RTRIM(n.cInvCode)) AS code FROM dbo.Inventory AS n\n"
    "  WHERE n.dEDate IS NULL AND ISNULL(n.bService, 0) = 0 AND ISNULL(n.bInvBatch, 0) = 0\n"
    "    AND ISNULL(n.bInvQuality, 0) = 0 AND ISNULL(n.iGroupType, 0) = 0\n"
    "    AND LTRIM(RTRIM(n.cInvCode)) " + _SAFE + " AND LEN(LTRIM(RTRIM(n.cInvCode))) <= 60\n"
    "  ORDER BY n.cInvCode\n"
    ") AS i;\n"
)


def stock_state_sql() -> str:
    """一行：<启用日期>|<有已月结月份>|<存货核算已期初记账>|<期初结存单张数>，例如 2026-01-01|1|0|12。"""
    return _STATE


def stock_pick_sql() -> str:
    """一行：<仓库编码>|<存货编码>；挑不到时没有行。"""
    return _PICK


def stock_opening_line_sql(doc_id: int) -> str:
    """读取期初结存单明细行：AutoID|iQuantity|iUnitCost|iPrice。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), AutoID) + N'|' + CONVERT(varchar(40), ISNULL(iQuantity, 0))"
        " + N'|' + CONVERT(varchar(40), ISNULL(iUnitCost, 0)) + N'|' + CONVERT(varchar(40), ISNULL(iPrice, 0)) AS v\n"
        f"FROM dbo.rdrecords34 WHERE ID = {int(doc_id)} ORDER BY AutoID;\n"
    )


def stock_opening_unverified_sql() -> str:
    """挑一张未审核的期初结存单（ID|AutoID），供已月结更新拒绝测试。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.ID) + N'|' + CONVERT(varchar(20), b.AutoID) AS v\n"
        "FROM dbo.rdrecord34 AS h JOIN dbo.rdrecords34 AS b ON b.ID = h.ID\n"
        "WHERE h.cVouchType = N'34' AND ISNULL(LTRIM(RTRIM(h.cHandler)), N'') = N''\n"
        "ORDER BY h.ID DESC;\n"
    )


def stock_opening_lines_sql(doc_id: int) -> str:
    """读取期初结存单全部明细行：AutoID|cInvCode|iQuantity|iUnitCost|iPrice。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), AutoID) + N'|' + LTRIM(RTRIM(cInvCode))"
        " + N'|' + CONVERT(varchar(40), ISNULL(iQuantity, 0))"
        " + N'|' + CONVERT(varchar(40), ISNULL(iUnitCost, 0)) + N'|' + CONVERT(varchar(40), ISNULL(iPrice, 0)) AS v\n"
        f"FROM dbo.rdrecords34 WHERE ID = {int(doc_id)} ORDER BY AutoID;\n"
    )


def stock_opening_extra_pick_sql() -> str:
    """挑第二个普通存货、第二个非货位仓、一个批次存货，以及一个货位管理仓库与非末级货位（供增行、换仓、拒绝检查）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:'\n"
        "  + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cInvCode)) FROM dbo.Inventory\n"
        "      WHERE dEDate IS NULL AND ISNULL(bService, 0) = 0 AND ISNULL(bInvBatch, 0) = 0\n"
        "        AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0\n"
        "        AND cInvCode > (SELECT MIN(cInvCode) FROM dbo.Inventory\n"
        "          WHERE dEDate IS NULL AND ISNULL(bService, 0) = 0 AND ISNULL(bInvBatch, 0) = 0\n"
        "            AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0)\n"
        "      ORDER BY cInvCode), N'')\n"
        "  + N'|' + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cWhCode)) FROM dbo.Warehouse\n"
        "      WHERE dWhEndDate IS NULL AND ISNULL(bWhPos, 0) = 0\n"
        "        AND cWhCode > (SELECT MIN(cWhCode) FROM dbo.Warehouse WHERE dWhEndDate IS NULL AND ISNULL(bWhPos, 0) = 0)\n"
        "      ORDER BY cWhCode), N'')\n"
        "  + N'|' + ISNULL((SELECT TOP (1) LTRIM(RTRIM(cInvCode)) FROM dbo.Inventory\n"
        "      WHERE dEDate IS NULL AND ISNULL(bService, 0) = 0 AND ISNULL(bInvBatch, 0) = 1\n"
        "        AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0 ORDER BY cInvCode), N'')\n"
        "  + N'|' + ISNULL((SELECT TOP (1) LTRIM(RTRIM(w.cWhCode)) + N':' + LTRIM(RTRIM(p1.cPosCode)) + N':' + ISNULL(LTRIM(RTRIM(p0.cPosCode)), N'')\n"
        "      FROM dbo.Warehouse AS w\n"
        "      JOIN dbo.Position AS p1 ON p1.cWhCode = w.cWhCode AND ISNULL(p1.bPosEnd, 0) = 1\n"
        "      OUTER APPLY (SELECT TOP (1) cPosCode FROM dbo.Position WHERE cWhCode = w.cWhCode AND ISNULL(bPosEnd, 0) = 0 ORDER BY cPosCode) AS p0\n"
        "      WHERE w.dWhEndDate IS NULL AND ISNULL(w.bWhPos, 0) = 1 ORDER BY w.cWhCode, p1.cPosCode), N'') AS v;\n"
    )


def stock_opening_samples() -> list[tuple[str, str]]:
    return [
        ("stock-opening-state", stock_state_sql()),
        ("stock-opening-pick", stock_pick_sql()),
        ("stock-opening-line", stock_opening_line_sql(1)),
        ("stock-opening-lines", stock_opening_lines_sql(1)),
        ("stock-opening-extra-pick", stock_opening_extra_pick_sql()),
        ("stock-opening-unverified", stock_opening_unverified_sql()),
    ]
