"""固定资产变动单用例（fa_change）的挑单与回读 SQL。

只读。每条 SQL 输出一行 ROW:<值>（多列用 | 分隔）。拼进 SQL 的编码只接受 [0-9A-Za-z._-]（safe_lot），
挑出的编码也在 SQL 里按同一字符集过滤，免得回到 Python 后再拼进下一条 SQL 时出错。
"""

from __future__ import annotations

from co.e2e.casespec.stock_plus_sql import safe_lot

_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"
# 卡片当前版本：同一卡片编号下 sCardID 最大的一行。
_CUR = "(SELECT v.sCardNum AS num, MAX(v.sCardID) AS id FROM dbo.fa_Cards AS v GROUP BY v.sCardNum)"


def _one(expr: str, frm: str = "") -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v" + ("\n" + frm if frm else "") + ";\n"


def _txt(expr: str, width: int = 80) -> str:
    return f"ISNULL(LTRIM(RTRIM(CONVERT(nvarchar({width}), {expr}))), N'')"


def _period_start() -> str:
    """固定资产当前期间的第一天：AccInformation FA dWritableDate 所在月的 1 日（每张变动单成功后可写日期会在期间内前移）。"""
    value = (
        "(SELECT MAX(LTRIM(RTRIM(CONVERT(nvarchar(40), a.cValue)))) FROM dbo.AccInformation AS a"
        " WHERE a.cSysID = N'FA' AND a.cName = N'dWritableDate')"
    )
    day = f"TRY_CONVERT(datetime, {value})"
    return f"(SELECT CONVERT(date, DATEADD(month, DATEDIFF(month, 0, {day}), 0)) AS d) AS x"


def fa_change_ref_sql() -> str:
    """参照卡片：最新一张在役、本期之前录入（不是本期新增）、当前使用状况合规的卡片。
    卡片编号|资产编号|当前版本 lOptID|当前原值（4 位小数）|使用状况；没有为空。
    资产编号必须非空且只属于这一张卡片（U8 按资产编号定位变动单，桥不让共用资产编号的卡片做变动单）。"""
    cols = ("h.sCardNum", "h.sAssetNum", "h.sStatusID")
    safe = "".join(f"\n  AND {_txt(col)} <> N'' AND {_txt(col)} {_SAFE}" for col in cols)
    expr = (
        f"{_txt('h.sCardNum')}\n  + N'|' + {_txt('h.sAssetNum')}\n  + N'|' + CONVERT(varchar(12), h.lOptID)"
        f"\n  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(h.dblValue, 0)))\n  + N'|' + {_txt('h.sStatusID')}"
    )
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {expr} AS v
FROM dbo.fa_Cards AS h
JOIN {_CUR} AS cur ON cur.id = h.sCardID
CROSS JOIN {_period_start()}
WHERE h.dDisposeDate IS NULL AND x.d IS NOT NULL AND h.dInputDate < x.d{safe}
  AND (SELECT COUNT(DISTINCT c2.sCardNum) FROM dbo.fa_Cards AS c2 WHERE c2.sAssetNum = h.sAssetNum) = 1
ORDER BY h.sCardID DESC;
"""


def fa_change_state_sql(card: str) -> str:
    """卡片的版本数|变动单数|当前版本 lOptID|当前原值（4 位小数）|当前使用状况。"""
    key = safe_lot(card)
    cur = f"(SELECT TOP (1) {{col}} FROM dbo.fa_Cards AS c WHERE c.sCardNum = N'{key}' ORDER BY c.sCardID DESC)"
    expr = (
        f"CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.fa_Cards AS c WHERE c.sCardNum = N'{key}'))"
        f"\n  + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.fa_Vouchers AS v WHERE v.sCardNum = N'{key}'))"
        f"\n  + N'|' + ISNULL({cur.format(col='CONVERT(varchar(12), c.lOptID)')}, N'')"
        f"\n  + N'|' + ISNULL({cur.format(col='CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(c.dblValue, 0)))')}, N'')"
        f"\n  + N'|' + ISNULL({cur.format(col='LTRIM(RTRIM(c.sStatusID))')}, N'')"
    )
    return _one(expr)


def fa_change_voucher_sql(card: str, change_no: str) -> str:
    """变动单（卡片、单号）：类型|期间|新版本 lOptID|变动前版本 lPreOptID；没有这张单时无行。"""
    key, no = safe_lot(card), safe_lot(change_no)
    expr = (
        "CONVERT(varchar(6), v.iVoucherType) + N'|' + CONVERT(varchar(6), ISNULL(v.iTransPeriod, 0))"
        "\n  + N'|' + CONVERT(varchar(12), v.lOptID) + N'|' + CONVERT(varchar(12), ISNULL(v.lPreOptID, 0))"
    )
    return _one(expr, f"FROM dbo.fa_Vouchers AS v WHERE v.sCardNum = N'{key}' AND v.sNum = N'{no}'")


def fa_change_samples() -> list[tuple[str, str]]:
    return [
        ("fa-change-ref", fa_change_ref_sql()),
        ("fa-change-state", fa_change_state_sql("00001")),
        ("fa-change-voucher", fa_change_voucher_sql("00001", "00024")),
    ]
