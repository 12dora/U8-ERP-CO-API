"""存货核算暂估成本录入用例（ia_estimate）的挑行与回读 SQL。

只读。每条 SQL 输出一行 ROW:<值>（多列用 | 分隔）。入库单行 AutoID 进 SQL 前一律转成 int。
"""

from __future__ import annotations

_FROM = (
    "FROM dbo.rdrecords01 AS a\n"
    "JOIN dbo.rdrecord01 AS h ON h.ID = a.ID\n"
    "JOIN dbo.Warehouse AS w ON w.cWhCode = h.cWhCode\n"
)
# 窗体列表条件（未记账、非赠品、核算仓库）加桥收紧的范围：普通采购、主产品、没有采购结算和备份行。
_BASE = (
    "WHERE h.cVouchType = N'01' AND h.cBusType = N'普通采购' AND ISNULL(a.bGift, 0) = 0 AND ISNULL(a.iProductType, 0) = 0\n"
    "  AND a.bCosting = 1 AND ISNULL(w.bInCost, 0) = 1 AND a.iQuantity > 0\n"
    "  AND NOT EXISTS (SELECT 1 FROM dbo.ST_RdRecords_bak AS b WHERE b.AutoID = a.AutoID)\n"
)
_UNSETTLED = (
    "  AND ISNULL(a.iSQuantity, 0) = 0 AND NOT EXISTS (SELECT 1 FROM dbo.PurSettleVouchs AS s WHERE s.iRdsID = a.AutoID)\n"
)
_OPEN_MONTH = (
    "  AND NOT EXISTS (SELECT 1 FROM dbo.GL_mend AS m WHERE m.iyear = YEAR(h.dDate) AND m.iperiod = MONTH(h.dDate)"
    " AND ISNULL(m.bflag_IA, 0) <> 0)\n"
)


def _n(expr: str, scale: int) -> str:
    return f"ISNULL(CONVERT(varchar(60), CONVERT(decimal(30, {scale}), {expr})), N'')"


def estimate_ref_sql() -> str:
    """参照行：最新一行未记账、未结算、已有单价和金额（单价 = 暂估单价、金额 = 暂估金额）、
    所在存货核算月份未结账、金额最多 2 位小数、单价最多 6 位小数的普通采购入库单行。入库单行 ID|单价|金额（4 位小数）|数量；没有为空。"""
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP (1) N'ROW:' + CONVERT(varchar(12), a.AutoID) + N'|' + {_n('a.iUnitCost', 10)} + N'|' + {_n('a.iPrice', 4)}"
        f" + N'|' + {_n('a.iQuantity', 10)} AS v\n{_FROM}{_BASE}{_UNSETTLED}{_OPEN_MONTH}"
        "  AND ISNULL(a.cbAccounter, N'') = N'' AND a.iUnitCost IS NOT NULL AND a.iPrice IS NOT NULL\n"
        "  AND a.faCost = a.iUnitCost AND a.iAPrice = a.iPrice\n"
        "  AND a.iPrice = ROUND(a.iPrice, 2) AND a.iUnitCost = ROUND(a.iUnitCost, 6)\n"
        "ORDER BY a.AutoID DESC;\n"
    )


def estimate_state_sql(line: int) -> str:
    """一行的单价|暂估单价|金额|暂估金额|税额|价税合计|原币金额|原币价税合计|原币税额|原币单价|原币含税单价（各列文本，空为空）。"""
    cols = (
        _n("a.iUnitCost", 10), _n("a.faCost", 10), _n("a.iPrice", 4), _n("a.iAPrice", 4), _n("a.iTaxPrice", 4), _n("a.iSum", 4),
        _n("a.iOriMoney", 4), _n("a.iOriSum", 4), _n("a.iOriTaxPrice", 4), _n("a.iOriCost", 6), _n("a.iOriTaxCost", 6),
    )
    joined = " + N'|' + ".join(cols)
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT N'ROW:' + {joined} AS v\n"
        f"FROM dbo.rdrecords01 AS a WHERE a.AutoID = {int(line)};\n"
    )


def estimate_posted_sql() -> str:
    """已记账的普通采购入库单行（闸门 409 用）；没有为空。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + CONVERT(varchar(12), a.AutoID) AS v\n"
        f"{_FROM}{_BASE}  AND ISNULL(a.cbAccounter, N'') <> N''\nORDER BY a.AutoID DESC;\n"
    )


def estimate_settled_sql() -> str:
    """未记账但已有采购结算的普通采购入库单行（闸门 409 用）；没有为空。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + CONVERT(varchar(12), a.AutoID) AS v\n"
        f"{_FROM}{_BASE}  AND ISNULL(a.cbAccounter, N'') = N'' AND ISNULL(a.iSQuantity, 0) > 0\nORDER BY a.AutoID DESC;\n"
    )


def estimate_missing_sql() -> str:
    """一个不存在的入库单行 ID（最大 AutoID 加 100000，不超过 int 上限）。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(12), CASE WHEN MAX(a.AutoID) < 2000000000"
        " THEN MAX(a.AutoID) + 100000 ELSE 1 END) AS v FROM dbo.rdrecords01 AS a;\n"
    )


def estimate_samples() -> list[tuple[str, str]]:
    return [
        ("ia-estimate-ref", estimate_ref_sql()),
        ("ia-estimate-state", estimate_state_sql(1001)),
        ("ia-estimate-posted", estimate_posted_sql()),
        ("ia-estimate-settled", estimate_settled_sql()),
        ("ia-estimate-missing", estimate_missing_sql()),
    ]
