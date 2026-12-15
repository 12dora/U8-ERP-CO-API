"""蓝字销售发票参照发货单立账字段（invoice_credit）的挑单与回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id），日期只接受 yyyy-MM-dd，再拼进 SQL。
挑单（来源发货行必须有剩余可开票数量 >= 1 的销售出库行，与桥 SaleOutLink.Pick 同一个条件）覆盖三类来源发货单：发货后/款到发货（bCredit=1、协议 iLZYJ=0 且到期日早于今天）、开票后（bCredit=0、协议 iLZYJ=1）、无协议。
"""

from __future__ import annotations

from datetime import date

from co.e2e.casespec.invoice_out_link_sql import invoice_out_link_samples
from co.e2e.casespec.stock_misc_sql import safe_id


def _iso_day(raw: str) -> str:
    text = (raw or "").strip()
    return date.fromisoformat(text).isoformat()


def _base_where() -> str:
    return (
        "  d.cVouchType = N'05'\n"
        "  AND LTRIM(RTRIM(ISNULL(cu.cCusRegCode, N''))) <> N''\n"
        "  AND ISNULL(d.bFirst, 0) = 0\n"
        "  AND ISNULL(d.bReturnFlag, 0) = 0\n"
        "  AND LTRIM(RTRIM(ISNULL(d.cVerifier, N''))) <> N''\n"
        "  AND d.dverifydate IS NOT NULL\n"
        "  AND LTRIM(RTRIM(ISNULL(d.cCloser, N''))) = N''\n"
        "  AND (d.iswfcontrolled = 0 OR d.iswfcontrolled IS NULL)\n"
        "  AND l.iDLsID > 0\n"
        "  AND LTRIM(RTRIM(ISNULL(l.cSCloser, N''))) = N''\n"
        "  AND ISNULL(l.fVeriBillQty, 0) = 0\n"
        "  AND ISNULL(l.fretqtywkp, 0) = 0\n"
        "  AND ROUND(ISNULL(l.iQuantity, 0) - ISNULL(l.iSettleQuantity, 0), 4, 1) >= 1\n"
        "  AND EXISTS (SELECT 1 FROM dbo.rdrecords32 AS r WHERE r.iDLsID = l.iDLsID AND ISNULL(r.iQuantity, 0) > 0\n"
        "    AND r.iQuantity - ISNULL(r.fSettleQty, 0) >= 1)\n"
        "  AND NOT EXISTS (\n"
        "    SELECT 1 FROM dbo.SaleBillVouchs AS b\n"
        "    JOIN dbo.SaleBillVouch AS s ON s.SBVID = b.SBVID\n"
        "    WHERE b.iDLsID = l.iDLsID AND LTRIM(RTRIM(ISNULL(s.cChecker, N''))) <> N''\n"
        "  )"
    )


# 纯天数协议（桥只给这类协议算到期日），挑单只挑它们。与桥 SaleCredit.PlainZero 同一个判法：这十列都必须是 0，NULL 不算（桥按非纯天数 409 拒绝，
# 所以这里不能用 ISNULL 当 0 挑进来）；iPLNum、dblZQNum 为 NULL 时桥读成 0（TermsSql 的 isnull），这里同样。test_casespec_invoice_credit 核对两边的列名一致。
PLAIN_ZERO_COLUMNS = ("iLZFS", "iMon", "iDay1", "iDay2", "iDay3", "iLZJZ", "iZQ", "iGDSZR1", "iGDSZR2", "iGDSZR3")
PLAIN_TERMS = "".join(f"  AND a.{name} = 0\n" for name in PLAIN_ZERO_COLUMNS)


def pick_dispatch_credit_sql(today: str) -> str:
    """发货后/款到发货（bCredit=1、协议 iLZYJ=0 且到期日早于 today）：DLID|iDLsID|协议|立账日|账期|到期日。"""
    day = _iso_day(today)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1)\n"
        "  N'ROW:' + CONVERT(varchar(20), d.DLID) + N'|' + CONVERT(varchar(20), l.iDLsID)\n"
        "  + N'|' + LTRIM(RTRIM(d.cGatheringPlan))\n"
        "  + N'|' + ISNULL(CONVERT(varchar(10), d.dCreditStart, 23), N'')\n"
        "  + N'|' + ISNULL(CONVERT(varchar(20), d.iCreditDays), N'')\n"
        "  + N'|' + CONVERT(varchar(10), d.dGatheringDate, 23) AS v\n"
        "FROM dbo.DispatchList AS d\n"
        "JOIN dbo.DispatchLists AS l ON l.DLID = d.DLID\n"
        "JOIN dbo.Customer AS cu ON cu.cCusCode = d.cCusCode\n"
        "JOIN dbo.AA_Agreement AS a ON a.cCode = LTRIM(RTRIM(d.cGatheringPlan))\n"
        f"WHERE {_base_where()}\n"
        "  AND ISNULL(d.bCredit, 0) = 1\n"
        "  AND LTRIM(RTRIM(ISNULL(d.cGatheringPlan, N''))) <> N''\n"
        "  AND ISNULL(a.iLZYJ, -1) = 0\n"
        "  AND d.dGatheringDate IS NOT NULL\n"
        f"  AND CONVERT(date, d.dGatheringDate) < CONVERT(date, N'{day}', 23)\n"
        "ORDER BY d.DLID DESC, l.iDLsID;\n"
    )


def pick_invoice_credit_sql() -> str:
    """开票后（bCredit=0、协议 iLZYJ=1）：DLID|iDLsID|协议|iPLNum|dblZQNum。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1)\n"
        "  N'ROW:' + CONVERT(varchar(20), d.DLID) + N'|' + CONVERT(varchar(20), l.iDLsID)\n"
        "  + N'|' + LTRIM(RTRIM(d.cGatheringPlan))\n"
        "  + N'|' + CONVERT(varchar(20), ISNULL(a.iPLNum, 0))\n"
        "  + N'|' + CONVERT(varchar(20), CONVERT(int, ISNULL(a.dblZQNum, 0))) AS v\n"
        "FROM dbo.DispatchList AS d\n"
        "JOIN dbo.DispatchLists AS l ON l.DLID = d.DLID\n"
        "JOIN dbo.Customer AS cu ON cu.cCusCode = d.cCusCode\n"
        "JOIN dbo.AA_Agreement AS a ON a.cCode = LTRIM(RTRIM(d.cGatheringPlan))\n"
        f"WHERE {_base_where()}\n"
        "  AND ISNULL(d.bCredit, 0) = 0\n"
        "  AND LTRIM(RTRIM(ISNULL(d.cGatheringPlan, N''))) <> N''\n"
        "  AND ISNULL(a.iLZYJ, -1) = 1\n"
        + PLAIN_TERMS
        + "ORDER BY d.DLID DESC, l.iDLsID;\n"
    )


def pick_no_plan_sql() -> str:
    """无收付款协议的发货行：DLID|iDLsID。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1)\n"
        "  N'ROW:' + CONVERT(varchar(20), d.DLID) + N'|' + CONVERT(varchar(20), l.iDLsID) AS v\n"
        "FROM dbo.DispatchList AS d\n"
        "JOIN dbo.DispatchLists AS l ON l.DLID = d.DLID\n"
        "JOIN dbo.Customer AS cu ON cu.cCusCode = d.cCusCode\n"
        f"WHERE {_base_where()}\n"
        "  AND LTRIM(RTRIM(ISNULL(d.cGatheringPlan, N''))) = N''\n"
        "ORDER BY d.DLID DESC, l.iDLsID;\n"
    )


def inv_credit_sql(inv: str) -> str:
    """销售发票表头立账字段：bCredit|cGatheringPlan|dCreditStart|iCreditDays|dGatheringDate。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:'\n"
        "  + CONVERT(varchar(5), CONVERT(int, ISNULL(h.bCredit, 0)))\n"
        "  + N'|' + LTRIM(RTRIM(ISNULL(h.cGatheringPlan, N'')))\n"
        "  + N'|' + ISNULL(CONVERT(varchar(10), h.dCreditStart, 23), N'')\n"
        "  + N'|' + ISNULL(CONVERT(varchar(20), h.iCreditDays), N'')\n"
        "  + N'|' + ISNULL(CONVERT(varchar(10), h.dGatheringDate, 23), N'') AS v\n"
        f"FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {safe_id(inv)};\n"
    )


def ar_detail_sql(inv: str) -> str:
    """销售发票的应收明细原始登记行：条数|到期日|其中 bCredit=1 的条数。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:'\n"
        "  + CONVERT(varchar(12), COUNT(d.Auto_ID))\n"
        "  + N'|' + ISNULL(CONVERT(varchar(10), MAX(d.dGatheringDate), 23), N'')\n"
        "  + N'|' + CONVERT(varchar(12), ISNULL(SUM(CASE WHEN d.bCredit = 1 THEN 1 ELSE 0 END), 0)) AS v\n"
        "FROM dbo.Ar_Detail AS d\n"
        "INNER JOIN dbo.SaleBillVouch AS h ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode\n"
        f"WHERE h.SBVID = {safe_id(inv)} AND d.cProcStyle = d.cVouchType;\n"
    )


def disp_credit_flag_sql(dlid: str) -> str:
    """来源发货单的 bCredit（0/1）。发货单本身不进 Ar_Detail，发货单一侧的立账只看这一列。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(5), CONVERT(int, ISNULL(bCredit, 0))) AS v\n"
        f"FROM dbo.DispatchList WHERE DLID = {safe_id(dlid)};\n"
    )


def invoice_credit_samples() -> list[tuple[str, str]]:
    return [
        ("ic-pick-disp", pick_dispatch_credit_sql("2026-12-14")),
        ("ic-pick-inv", pick_invoice_credit_sql()),
        ("ic-pick-noplan", pick_no_plan_sql()),
        ("ic-head", inv_credit_sql("101")),
        ("ic-ar-detail", ar_detail_sql("101")),
        ("ic-disp-flag", disp_credit_flag_sql("100")),
        *invoice_out_link_samples(),
    ]
