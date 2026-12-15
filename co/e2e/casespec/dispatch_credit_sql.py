"""发货单参照销售订单生单立账字段（dispatch_credit）的挑单与回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id）。在 flow_pick_sql.so_ship_sql（已审核未关闭、行剩余可发 >= 1、
存货不管批次、某个不管货位的仓库有现存量）上再按订单的收付款协议分四类：
款到发货（iLZYJ=0 且 iPLNum、dblZQNum 都是 0）、发货后N天（iLZYJ=0 且账期 > 0）、开票后N天（iLZYJ=1）、无协议。
协议只挑纯天数的（桥只给这类算到期日），见 invoice_credit_sql.PLAIN_TERMS。
"""

from __future__ import annotations

from co.e2e.casespec.flow_pick_sql import so_ship_sql
from co.e2e.casespec.invoice_credit_sql import PLAIN_TERMS
from co.e2e.casespec.stock_misc_sql import safe_id

_COND = {
    "prepaid": "  AND ISNULL(a.iLZYJ, -1) = 0 AND ISNULL(a.iPLNum, 0) = 0 AND ISNULL(a.dblZQNum, 0) = 0\n" + PLAIN_TERMS,
    "after_ship": "  AND ISNULL(a.iLZYJ, -1) = 0 AND ISNULL(a.dblZQNum, 0) > 0\n" + PLAIN_TERMS,
    "after_bill": "  AND ISNULL(a.iLZYJ, -1) = 1\n" + PLAIN_TERMS,
    "none": "  AND LTRIM(RTRIM(ISNULL(m.cGatheringPlan, N''))) = N''\n",
}
_ANCHOR_SELECT = "N'|' + LTRIM(RTRIM(cs.cWhCode)) AS v"
_ANCHOR_WHERE = "WHERE LTRIM(RTRIM(ISNULL(m.cVerifier, N''))) <> N''"
_ANCHOR_ORDER = "ORDER BY m.ID DESC"


def _same_party(order: str) -> str:
    """与订单 order 同一客户、业务类型、币种、汇率、表头税率（发票参照多张发货单的同一方条件），且客户有税号（开票要求）。"""
    return (
        "  AND m.ID <> " + str(safe_id(order)) + "\n"
        "  AND EXISTS (SELECT 1 FROM dbo.SO_SOMain AS a0 JOIN dbo.Customer AS c0 ON c0.cCusCode = a0.cCusCode\n"
        f"    WHERE a0.ID = {safe_id(order)} AND a0.cCusCode = m.cCusCode AND ISNULL(a0.cBusType, N'') = ISNULL(m.cBusType, N'')\n"
        "      AND ISNULL(a0.cexch_name, N'') = ISNULL(m.cexch_name, N'') AND ISNULL(a0.iExchRate, 0) = ISNULL(m.iExchRate, 0)\n"
        "      AND ISNULL(a0.iTaxRate, 0) = ISNULL(m.iTaxRate, 0) AND LTRIM(RTRIM(ISNULL(c0.cCusRegCode, N''))) <> N'')\n"
    )


def pick_so_credit_sql(kind: str, same_as: str = "", skip: tuple[str, ...] = ()) -> str:
    """订单|订单行|仓库|协议|iPLNum|dblZQNum（无协议时协议为空、后两个 0）。same_as 非空时只挑与该订单同一方、能一起开票的订单；
    skip 里的订单不挑（上一次挑到的订单配不成对时换一张）。"""
    cond = _COND[kind] + (_same_party(same_as) if same_as else "")
    if skip:
        cond += "  AND m.ID NOT IN (" + ", ".join(str(safe_id(item)) for item in skip) + ")\n"
    sql = so_ship_sql()
    for anchor in (_ANCHOR_SELECT, _ANCHOR_WHERE, _ANCHOR_ORDER):
        if sql.count(anchor) != 1:
            raise ValueError("so_ship_sql 形状变了，找不到：" + anchor)
    sql = sql.replace(
        _ANCHOR_SELECT,
        "N'|' + LTRIM(RTRIM(cs.cWhCode))\n"
        "  + N'|' + LTRIM(RTRIM(ISNULL(m.cGatheringPlan, N'')))\n"
        "  + N'|' + CONVERT(varchar(12), ISNULL(a.iPLNum, 0))\n"
        "  + N'|' + CONVERT(varchar(12), CONVERT(int, ISNULL(a.dblZQNum, 0))) AS v",
    )
    sql = sql.replace(
        _ANCHOR_WHERE,
        "LEFT JOIN dbo.AA_Agreement AS a ON a.cCode = LTRIM(RTRIM(m.cGatheringPlan))\n" + _ANCHOR_WHERE,
    )
    return sql.replace(_ANCHOR_ORDER, cond + _ANCHOR_ORDER)


def disp_credit_sql(dlid: str) -> str:
    """发货单表头立账字段：bCredit|cGatheringPlan|dCreditStart|iCreditDays|dGatheringDate。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:'\n"
        "  + CONVERT(varchar(5), CONVERT(int, ISNULL(h.bCredit, 0)))\n"
        "  + N'|' + LTRIM(RTRIM(ISNULL(h.cGatheringPlan, N'')))\n"
        "  + N'|' + ISNULL(CONVERT(varchar(10), h.dCreditStart, 23), N'')\n"
        "  + N'|' + ISNULL(CONVERT(varchar(20), h.iCreditDays), N'')\n"
        "  + N'|' + ISNULL(CONVERT(varchar(10), h.dGatheringDate, 23), N'') AS v\n"
        f"FROM dbo.DispatchList AS h WHERE h.DLID = {safe_id(dlid)};\n"
    )


def dispatch_credit_samples() -> list[tuple[str, str]]:
    rows = [("dc-pick-" + kind, pick_so_credit_sql(kind)) for kind in _COND]
    rows.append(("dc-pick-party", pick_so_credit_sql("none", "100")))
    rows.append(("dc-head", disp_credit_sql("101")))
    return rows
