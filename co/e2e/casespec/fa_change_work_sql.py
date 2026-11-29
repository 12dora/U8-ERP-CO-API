"""固定资产变动单工作量用例（fa_change_work）的挑单与回读 SQL。

只读。每条 SQL 输出一行 ROW:<值>（多列用 | 分隔）。挑卡片的条件同 fa_change_types：当前版本、未减少、资产编号非空且只属于
这一张卡片、固定资产当前期间之前录入、只有一个使用部门；另要求卡片在计提折旧且当前方法不按工作量计提。
累计工作量取 fa_WorkLoad 当前年度行的 dblWorkT<当前期间>（U8 卡片导出同取这一列，桥的工作总量调整也按它填表头），没有行为 0。
"""

from __future__ import annotations

from co.e2e.casespec.fa_change_sql import _CUR, _SAFE, _one, _period_start, _txt
from co.e2e.casespec.fa_change_types_sql import _DEPRECIATING
from co.e2e.casespec.stock_plus_sql import safe_lot


def fa_work_method_sql() -> str:
    """计提折旧、按工作量计提（bNeedWorkInfo=1）的折旧方法编码，编码小的优先；没有为空。"""
    frm = (
        "FROM dbo.fa_Depreciations AS m WHERE ISNULL(m.bNeedWorkInfo, 0) = 1 AND m.bNeedDepr = 1"
        f" AND {_txt('m.sID')} <> N'' AND {_txt('m.sID')} {_SAFE}\nORDER BY m.sID"
    )
    return f"SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + {_txt('m.sID')} AS v\n{frm};\n"


def fa_change_work_pick_sql() -> str:
    """参照卡片：卡片编号|资产编号；挑不到没有行。"""
    safe = "".join(f"\n  AND {_txt(col)} <> N'' AND {_txt(col)} {_SAFE}" for col in ("h.sCardNum", "h.sAssetNum"))
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_txt('h.sCardNum')} + N'|' + {_txt('h.sAssetNum')} AS v
FROM dbo.fa_Cards AS h
JOIN {_CUR} AS cur ON cur.id = h.sCardID
CROSS JOIN {_period_start()}
WHERE h.dDisposeDate IS NULL AND x.d IS NOT NULL AND h.dInputDate < x.d{safe}
  AND {_DEPRECIATING}
  AND (SELECT COUNT(DISTINCT c2.sCardNum) FROM dbo.fa_Cards AS c2 WHERE c2.sAssetNum = h.sAssetNum) = 1
  AND (SELECT COUNT(*) FROM dbo.fa_DeptScale AS z WHERE z.sCardNum = h.sCardNum AND z.lOptID = h.lOptID) = 1
ORDER BY h.sCardNum;
"""


def _done_apply(key: str) -> str:
    """d.done：卡片在固定资产当前期间的累计工作量。fa_WorkLoad 按卡片、年度（iyear）一行，dblWorkT0（期初）到 dblWorkT12
    是各期末的累计工作量；年度、期间取可写日期所在月（同 fa_change_types_sql 的当前期间口径），没有行为 0。"""
    case = " ".join(f"WHEN {n} THEN w.dblWorkT{n}" for n in range(1, 13))
    return (
        f"CROSS JOIN {_period_start()}"
        f"\nOUTER APPLY (SELECT TOP (1) CASE MONTH(x.d) {case} ELSE w.dblWorkT0 END AS done FROM dbo.fa_WorkLoad AS w"
        f"\n  WHERE w.sCardNum = N'{key}' AND w.iyear = YEAR(x.d)) AS d"
    )


def fa_change_work_state_sql(card: str) -> str:
    """卡片当前版本：折旧方法|工作总量（4 位小数）|工作量单位|当前期间的累计工作量（4 位小数，没有工作量行为 0）。"""
    key = safe_lot(card)
    expr = (
        f"{_txt('c.sDeprMethodID')}\n  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(c.dblCanWork, 0)))"
        f"\n  + N'|' + {_txt('c.sWorkUnit')}\n  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(d.done, 0)))"
    )
    frm = (
        f"FROM dbo.fa_Cards AS c\n{_done_apply(key)}\nWHERE c.sCardNum = N'{key}'"
        f" AND c.sCardID = (SELECT MAX(f.sCardID) FROM dbo.fa_Cards AS f WHERE f.sCardNum = N'{key}')"
    )
    return _one(expr, frm)


def fa_change_work_samples() -> list[tuple[str, str]]:
    return [
        ("fa-change-work-method", fa_work_method_sql()),
        ("fa-change-work-pick", fa_change_work_pick_sql()),
        ("fa-change-work-state", fa_change_work_state_sql("00001")),
    ]
