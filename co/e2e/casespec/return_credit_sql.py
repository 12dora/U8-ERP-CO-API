"""退货单（红字发货单）立账字段用例（return_credit）的挑单 SQL。

只读；日期只接受 yyyy-MM-dd。来源是已审核、未关闭、有可退数量的蓝字发货行（挂未关闭的订单行，与桥参照发货单退货的前提一致），
发货日期早于今天，这样退货单日期（今天）与来源发货日期不同，能区分「按退货单日期起算」与「沿用来源的值」。
按来源发货单的收付款协议分三类：发货后N天（iLZYJ=0 且账期 > 0）、开票后N天（iLZYJ=1）、无协议；协议只挑纯天数的
（与 invoice_credit_sql.PLAIN_TERMS 同一个判法）。回读退货单表头用 dispatch_credit_sql.disp_credit_sql。
"""

from __future__ import annotations

from datetime import date

from co.e2e.casespec.invoice_credit_sql import PLAIN_TERMS
from co.e2e.casespec.returns_misc_readback_sql import SR_ROOM

_COND = {
    "after_ship": "  AND ISNULL(a.iLZYJ, -1) = 0 AND ISNULL(a.dblZQNum, 0) > 0\n" + PLAIN_TERMS,
    "after_bill": "  AND ISNULL(a.iLZYJ, -1) = 1\n" + PLAIN_TERMS,
    "none": "  AND LTRIM(RTRIM(ISNULL(h.cGatheringPlan, N''))) = N''\n",
}


def pick_return_credit_sql(kind: str, today: str) -> str:
    """发货单|发货行|协议|iPLNum|dblZQNum（无协议时协议为空、后两个 0）。kind 是 after_ship、after_bill 或 none。"""
    cond = _COND[kind]
    day = date.fromisoformat((today or "").strip()).isoformat()
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.DLID) + N'|' + CONVERT(varchar(20), x.iDLsID)\n"
        "  + N'|' + LTRIM(RTRIM(ISNULL(h.cGatheringPlan, N'')))\n"
        "  + N'|' + CONVERT(varchar(12), ISNULL(a.iPLNum, 0))\n"
        "  + N'|' + CONVERT(varchar(12), CONVERT(int, ISNULL(a.dblZQNum, 0))) AS v\n"
        "FROM dbo.DispatchList AS h\n"
        "JOIN dbo.DispatchLists AS x ON x.DLID = h.DLID\n"
        "JOIN dbo.SO_SODetails AS so ON so.iSOsID = x.iSOsID\n"
        "LEFT JOIN dbo.AA_Agreement AS a ON a.cCode = LTRIM(RTRIM(h.cGatheringPlan))\n"
        "WHERE h.cVouchType = N'05'\n"
        "  AND ISNULL(h.bReturnFlag, 0) = 0\n"
        "  AND ISNULL(h.bFirst, 0) = 0\n"
        "  AND LTRIM(RTRIM(ISNULL(h.cVerifier, N''))) <> N''\n"
        "  AND LTRIM(RTRIM(ISNULL(h.cCloser, N''))) = N''\n"
        f"  AND CONVERT(date, h.dDate) < CONVERT(date, N'{day}', 23)\n"
        "  AND LTRIM(RTRIM(ISNULL(x.cSCloser, N''))) = N''\n"
        "  AND LTRIM(RTRIM(ISNULL(so.cSCloser, N''))) = N''\n"
        "  AND ISNULL(so.iFHQuantity, 0) >= 1\n"
        f"  AND {SR_ROOM} >= 1\n"
        + cond
        + "ORDER BY h.DLID DESC, x.iDLsID;\n"
    )


def return_credit_samples() -> list[tuple[str, str]]:
    return [("rc-pick-" + kind, pick_return_credit_sql(kind, "2026-12-14")) for kind in _COND]
