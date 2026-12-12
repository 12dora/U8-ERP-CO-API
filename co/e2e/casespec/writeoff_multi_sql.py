"""多行发票核销用例（writeoff_multi、writeoff_line）的挑单和回读 SQL。只读；拼进去的只有校验过范围的正整数主键。

multi_samples() 进样例 SQL（samples.sample_sql），供离线测试过 SQL 守卫。
"""

from __future__ import annotations

_INT_MAX = 2147483647
_OPEN = "ISNULL(d.iDAmount_f, 0) - ISNULL(d.iCAmount_f, 0)"
_HOME = "(SELECT TOP (1) f.cexch_name FROM dbo.foreigncurrency AS f WHERE f.iotherused = -1)"


def _id(value: int) -> int:
    if type(value) is not int or not 1 <= value <= _INT_MAX:
        raise ValueError("主键不对")
    return value


def multi_pick_sql() -> str:
    """一行：<收款单 iID>|<行 ID>|<销售发票 SBVID>|<第一行 iBVid>|<第二行 iBVid>。

    已应收审核、本币、汇率 1 的销售发票，往来明细上余额不为 0 的行恰好两行（iBVid > 0）、每行余额都 ≥ 2（没有负数行），
    两行之和就是整张余额；按 iBVid 升序（U8 分摊的顺序）。同一客户下已审核、本币、汇率 1、不是预收、余额不小于整张发票余额的收款单行。
    两张单据的日期不晚于今天，本月应收未结账，都不受审批流控制。
    """
    return f"""SET NOCOUNT ON;
WITH o AS (
  SELECT d.cCoVouchType AS t, d.cCoVouchID AS c, d.cDwCode AS dw, ISNULL(d.iBVid, 0) AS line, SUM({_OPEN}) AS bal
  FROM dbo.Ar_Detail AS d
  WHERE d.cFlag = N'AR' AND d.cCoVouchType IN (N'26', N'27') AND d.iFlag < 3
  GROUP BY d.cCoVouchType, d.cCoVouchID, d.cDwCode, ISNULL(d.iBVid, 0)
  HAVING SUM({_OPEN}) <> 0
), inv AS (
  SELECT o.t, o.c, o.dw, SUM(o.bal) AS tot, MIN(o.line) AS l1
  FROM o GROUP BY o.t, o.c, o.dw
  HAVING COUNT(*) = 2 AND MIN(o.bal) >= 2 AND MIN(o.line) > 0
)
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.iID) + N'|' + CONVERT(varchar(20), b.ID) + N'|'
  + CONVERT(varchar(20), s.SBVID) + N'|' + CONVERT(varchar(20), inv.l1) + N'|'
  + CONVERT(varchar(20), (SELECT MIN(o2.line) FROM o AS o2 WHERE o2.t = inv.t AND o2.c = inv.c AND o2.dw = inv.dw
    AND o2.line > inv.l1)) AS v
FROM inv
INNER JOIN dbo.SaleBillVouch AS s ON s.cSBVCode = inv.c AND s.cVouchType = inv.t AND s.cCusCode = inv.dw
INNER JOIN dbo.Ap_CloseBill AS h ON h.cDwCode = inv.dw AND h.cFlag = N'AR' AND h.cVouchType = N'48'
INNER JOIN dbo.Ap_CloseBills AS b ON b.iID = h.iID
WHERE b.iRAmt_f >= inv.tot AND ISNULL(b.bPrePay, 0) = 0
  AND LTRIM(RTRIM(ISNULL(h.cCheckMan, N''))) <> N'' AND LTRIM(RTRIM(ISNULL(s.cVerifier, N''))) <> N''
  AND ISNULL(h.IsWfControlled, 0) = 0 AND ISNULL(s.iswfcontrolled, 0) = 0
  AND h.cexch_name = {_HOME} AND s.cexch_name = h.cexch_name AND ISNULL(h.iExchRate, 0) = 1 AND ISNULL(s.iExchRate, 0) = 1
  AND h.dVouchDate <= CONVERT(date, GETDATE()) AND s.dDate <= CONVERT(date, GETDATE())
  AND NOT EXISTS (SELECT 1 FROM dbo.GL_mend AS m WHERE m.iyear = YEAR(GETDATE()) AND m.iperiod = MONTH(GETDATE())
    AND ISNULL(m.bflag_AR, 0) <> 0)
ORDER BY h.iID DESC, b.ID, s.SBVID DESC;
"""


def multi_state_sql(line: int, invoice: int, lines: tuple[int, int]) -> str:
    """一行：<收款单行余额>|<发票合计余额>|<第一行余额>|<第二行余额>|<发票上的 9P 行数>|<余额为负的行数>。

    余额口径同桥（往来明细 iFlag<3，借减贷，原币）。发票按 SBVID 找到单号和类型，客户取原始行。
    """
    first, second = (_id(value) for value in lines)
    inv = (
        "d.cFlag = N'AR' AND d.iFlag < 3 AND d.cCoVouchType = s.cVouchType AND d.cCoVouchID = s.cSBVCode"
        " AND d.cDwCode = s.cCusCode"
    )

    def one(extra: str) -> str:
        return f"ISNULL((SELECT SUM({_OPEN}) FROM dbo.Ar_Detail AS d WHERE {inv}{extra}), 0)"

    money = "CONVERT(varchar(40), CONVERT(decimal(28, 2), {}))"
    negative = (
        f"(SELECT COUNT(*) FROM (SELECT ISNULL(d.iBVid, 0) AS l FROM dbo.Ar_Detail AS d WHERE {inv}"
        f" GROUP BY ISNULL(d.iBVid, 0) HAVING SUM({_OPEN}) < 0) AS n)"
    )
    rows = (
        "(SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE d.cFlag = N'AR' AND d.cProcStyle = N'9P'"
        " AND d.cCoVouchType = s.cVouchType AND d.cCoVouchID = s.cSBVCode)"
    )
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + " + money.format("ISNULL(b.iRAmt_f, 0)")
        + " + N'|' + " + money.format(one(""))
        + " + N'|' + " + money.format(one(f" AND d.iBVid = {first}"))
        + " + N'|' + " + money.format(one(f" AND d.iBVid = {second}"))
        + f" + N'|' + CONVERT(varchar(12), {rows}) + N'|' + CONVERT(varchar(12), {negative}) AS v\n"
        f"FROM dbo.Ap_CloseBills AS b CROSS JOIN dbo.SaleBillVouch AS s WHERE b.ID = {_id(line)}"
        f" AND s.SBVID = {_id(invoice)};\n"
    )


def line_mode_sql() -> str:
    """一行：应收核销方式 AccInformation（AR、iGatherVertStyle）的值，去掉首尾空白；没有该选项时为空串。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + ISNULL((SELECT TOP (1) LTRIM(RTRIM(CONVERT(nvarchar(20), a.cValue))) FROM dbo.AccInformation AS a"
        " WHERE a.cSysID = N'AR' AND a.cName = N'iGatherVertStyle'), N'') AS v;\n"
    )


def multi_samples() -> list[tuple[str, str]]:
    return [
        ("hx-multi-pick", multi_pick_sql()),
        ("hx-multi-state", multi_state_sql(100, 200, (300, 301))),
        ("hx-line-mode", line_mode_sql()),
    ]
