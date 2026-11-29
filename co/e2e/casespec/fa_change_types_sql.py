"""固定资产变动单各类型用例（fa_change_types）的挑单与回读 SQL。

只读。每条 SQL 输出一行 ROW:<值>（多列用 | 分隔）。挑卡片的条件同现场实测的探针：当前版本、未减少、资产编号非空且只属于
这一张卡片、固定资产当前期间之前录入、只有一个使用部门；各类型另给出变动后的值（报文的 voucherdata）。
同一用例里每个类型挑不同的卡片（used 排除已经动过的）。累计折旧取 fa_DeprTransactions，口径同桥的档案 fa_card（ArcFa）。
"""

from __future__ import annotations

from co.e2e.casespec.fa_change_sql import _CUR, _SAFE, _one, _period_start, _txt
from co.e2e.casespec.stock_plus_sql import safe_lot

# 末级：没有以它为前缀的其他编码。
_LEAF = "NOT EXISTS (SELECT 1 FROM dbo.{table} AS s2 WHERE s2.{col} <> s.{col} AND s2.{col} LIKE s.{col} + N'_%')"
_NET = "ISNULL(h.dblValue, 0) - ISNULL(h.dblDecPreValueT, 0)"
# 卡片在计提折旧：使用状况和折旧方法都计提折旧，且不是工作量法。
_DEPRECIATING = (
    "EXISTS (SELECT 1 FROM dbo.fa_Status AS st WHERE st.sID = h.sStatusID AND st.bNeedDepr = 1)"
    "\n  AND EXISTS (SELECT 1 FROM dbo.fa_Depreciations AS w WHERE w.sID = h.sDeprMethodID AND w.bNeedDepr = 1"
    " AND w.bNeedWorkInfo = 0)"
)
# 没做过累计折旧调整：调整单不一定回写 fa_DeprTransactions，做过的卡片读到的累计折旧可能是旧的。
_UNADJUSTED = "NOT EXISTS (SELECT 1 FROM dbo.fa_Vouchers AS f WHERE f.sCardNum = h.sCardNum AND f.iVoucherType = 5)"


def _acc_apply() -> str:
    """a.acc：卡片在当前期间的累计折旧。已计提期间 P = fa_DeprList 本年不晚于当前月的最大期间（没有为 0），取 dblDeprT<P>；
    卡片在 P 期及以后才录入、dblDeprT<P> 为 0 时取期初。本年没有折旧行的卡片挑不到。"""
    case = " ".join(f"WHEN {n} THEN t.dblDeprT{n}" for n in range(13))
    return (
        "CROSS APPLY (SELECT ISNULL(MAX(l.iPeriod), 0) AS p FROM dbo.fa_DeprList AS l"
        "\n  WHERE l.iyear = YEAR(x.d) AND l.iPeriod <= MONTH(x.d)) AS q"
        "\nJOIN dbo.fa_DeprTransactions AS t ON t.sCardNum = h.sCardNum AND t.iyear = YEAR(x.d)"
        f"\nCROSS APPLY (SELECT CASE q.p {case} END AS tp) AS e"
        "\nCROSS APPLY (SELECT CONVERT(decimal(20, 2), ROUND(CASE WHEN t.iInputPeriod >= q.p AND e.tp = 0"
        "\n  THEN CASE WHEN t.iInputPeriod = 0 THEN t.dblDeprT0 ELSE t.dblInputDeprTotal END"
        "\n  ELSE e.tp END, 2)) AS acc) AS a"
    )


def _status() -> tuple[str, str, str, str]:
    """目标是另一个计提折旧的末级使用状况。"""
    leaf = _LEAF.format(table="fa_Status", col="sID")
    apply = (
        "CROSS APPLY (SELECT TOP (1) s.sID AS v FROM dbo.fa_Status AS s WHERE s.sID <> N'0' AND s.sID <> h.sStatusID"
        f"\n  AND s.bNeedDepr = 1 AND s.sID {_SAFE} AND {leaf} ORDER BY s.sID) AS y"
    )
    return "y.v", apply, "", "h.sCardNum"


def _life() -> tuple[str, str, str, str]:
    return "h.lLife + 1", "", "h.lLife BETWEEN 1 AND 998", "h.sCardNum"


def _method() -> tuple[str, str, str, str]:
    """卡片在计提折旧且不是工作量法；目标是别的卡片在用的非工作量法方法，用得多的优先。"""
    apply = (
        "CROSS APPLY (SELECT TOP (1) m.sID AS v FROM dbo.fa_Depreciations AS m WHERE m.sID <> h.sDeprMethodID"
        f"\n  AND m.sID {_SAFE} AND ISNULL(m.bNeedWorkInfo, 0) = 0"
        "\n  AND EXISTS (SELECT 1 FROM dbo.fa_Cards AS c3 WHERE c3.sDeprMethodID = m.sID AND c3.sCardNum <> h.sCardNum)"
        "\n  ORDER BY (SELECT COUNT(*) FROM dbo.fa_Cards AS c4 WHERE c4.sDeprMethodID = m.sID) DESC, m.sID) AS y"
    )
    return "y.v", apply, _DEPRECIATING, "h.sCardNum"


def _category() -> tuple[str, str, str, str]:
    leaf = _LEAF.format(table="fa_AssetTypes", col="sNum")
    apply = (
        "CROSS APPLY (SELECT TOP (1) s.sNum AS v FROM dbo.fa_AssetTypes AS s WHERE s.sNum <> h.sTypeNum"
        f"\n  AND s.sNum {_SAFE} AND {leaf} ORDER BY s.sNum) AS y"
    )
    return "y.v", apply, "", "h.sCardNum"


def _accumulated() -> tuple[str, str, str, str]:
    """变动后的累计折旧 = 现值 + 0.01，小于 原值 − 净残值 − 减值准备。"""
    target = "a.acc + 0.01"
    limit = f"CONVERT(decimal(20, 2), {_NET} - ISNULL(h.dblBV, 0))"
    where = f"{_DEPRECIATING}\n  AND {_UNADJUSTED}\n  AND a.acc >= 0 AND {target} < {limit}"
    return target, _acc_apply(), where, "h.sCardNum"


def _salvage() -> tuple[str, str, str, str]:
    """变动后的净残值取原值的 5% 或 3%（让 U8 换算的净残值率一定改变），且 累计折旧 + 净残值 + 减值准备 小于原值；
    有累计折旧的卡片优先。"""
    apply = _acc_apply() + (
        "\nCROSS APPLY (SELECT CONVERT(decimal(18, 2), CASE WHEN ISNULL(h.dblBV, 0) < ISNULL(h.dblValue, 0) * 0.04"
        "\n  THEN ISNULL(h.dblValue, 0) * 0.05 ELSE ISNULL(h.dblValue, 0) * 0.03 END) AS v) AS y"
    )
    where = (
        f"{_DEPRECIATING}\n  AND {_UNADJUSTED}\n  AND y.v >= 0 AND y.v < CONVERT(decimal(20, 2), {_NET}) - a.acc"
        "\n  AND y.v <> CONVERT(decimal(18, 2), ISNULL(h.dblBV, 0))"
    )
    return "y.v", apply, where, "CASE WHEN a.acc > 0 THEN 0 ELSE 1 END, h.sCardNum"


# 变动类型 →（变动后的值, CROSS APPLY, 附加条件, 排序）。
_PICKS = {4: _status, 5: _accumulated, 6: _life, 7: _method, 9: _salvage, 10: _category}
# 变动类型 → 卡片上跟着变的列。5 不在 fa_Cards 上（实测做完 dblDecDeprT 不变），按变动单记的值核对。
_COLUMNS = {4: "sStatusID", 6: "lLife", 7: "sDeprMethodID", 9: "dblBV", 10: "sTypeNum"}


def fa_change_pick_sql(kind: int, used: tuple[str, ...] = ()) -> str:
    """类型 kind 的参照卡片（不含 used 里的卡片编号）：卡片编号|资产编号|变动后的值；挑不到没有行。"""
    value, apply, where, order = _PICKS[kind]()
    safe = "".join(f"\n  AND {_txt(col)} <> N'' AND {_txt(col)} {_SAFE}" for col in ("h.sCardNum", "h.sAssetNum"))
    extra = f"\n  AND {where}" if where else ""
    if used:
        taken = ", ".join(f"N'{safe_lot(card)}'" for card in used)
        extra += f"\n  AND h.sCardNum NOT IN ({taken})"
    expr = f"{_txt('h.sCardNum')}\n  + N'|' + {_txt('h.sAssetNum')}\n  + N'|' + {_txt(value)}"
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {expr} AS v
FROM dbo.fa_Cards AS h
JOIN {_CUR} AS cur ON cur.id = h.sCardID
CROSS JOIN {_period_start()}
{apply}
WHERE h.dDisposeDate IS NULL AND x.d IS NOT NULL AND h.dInputDate < x.d{safe}{extra}
  AND (SELECT COUNT(DISTINCT c2.sCardNum) FROM dbo.fa_Cards AS c2 WHERE c2.sAssetNum = h.sAssetNum) = 1
  AND (SELECT COUNT(*) FROM dbo.fa_DeptScale AS z WHERE z.sCardNum = h.sCardNum AND z.lOptID = h.lOptID) = 1
ORDER BY {order};
"""


def fa_change_column_sql(card: str, kind: int) -> str:
    """卡片当前版本上类型 kind 改的那一列（数值列转 4 位小数）。"""
    column = _COLUMNS[kind]
    expr = f"CONVERT(decimal(28, 4), ISNULL(c.{column}, 0))" if column == "dblBV" else f"c.{column}"
    frm = f"FROM dbo.fa_Cards AS c WHERE c.sCardNum = N'{safe_lot(card)}'\nORDER BY c.sCardID DESC"
    return f"SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + {_txt(expr)} AS v\n{frm};\n"


def fa_change_content_sql(card: str, change_no: str) -> str:
    """变动单记的变动前内容|变动后内容。"""
    key, no = safe_lot(card), safe_lot(change_no)
    expr = f"{_txt('v.sBeforeVoucher')} + N'|' + {_txt('v.sAfterVoucher')}"
    return _one(expr, f"FROM dbo.fa_Vouchers AS v WHERE v.sCardNum = N'{key}' AND v.sNum = N'{no}'")


def fa_change_types_samples() -> list[tuple[str, str]]:
    picks = [(f"fa-change-pick-{kind}", fa_change_pick_sql(kind)) for kind in sorted(_PICKS)]
    columns = [(f"fa-change-column-{kind}", fa_change_column_sql("00001", kind)) for kind in sorted(_COLUMNS)]
    return picks + columns + [("fa-change-content", fa_change_content_sql("00001", "00007"))]
