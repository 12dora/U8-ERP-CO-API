"""多行蓝字发票红票对冲用例（red_offset_multi）的挑单和回读 SQL。只读；拼进去的只有校验过的单据类型、单号和正整数行号。

red_multi_samples() 进样例 SQL（samples.sample_sql），供离线测试过 SQL 守卫。
"""

from __future__ import annotations

import re

_INT_MAX = 2147483647
_OPEN = "ISNULL(d.iDAmount_f, 0) - ISNULL(d.iCAmount_f, 0)"
_HOME = "(SELECT TOP (1) f.cexch_name FROM dbo.foreigncurrency AS f WHERE f.iotherused = -1)"
_CODE = re.compile(r"^[0-9A-Za-z._-]{1,30}\Z")
_TYPES = frozenset({"26", "27", "R0"})


def _id(value: int) -> int:
    if type(value) is not int or not 1 <= value <= _INT_MAX:
        raise ValueError("行号不对")
    return value


def _doc(vtype: str, code: str, dw: str) -> tuple[str, str, str]:
    if vtype not in _TYPES or not isinstance(code, str) or _CODE.fullmatch(code) is None:
        raise ValueError("单据类型或单号不对")
    if not isinstance(dw, str) or _CODE.fullmatch(dw) is None:
        raise ValueError("往来单位编码不对")
    return vtype, code, dw


def red_multi_pick_sql() -> str:
    """一行：<客户>|<蓝字发票类型>|<蓝字发票号>|<第一行 iBVid>|<第二行 iBVid>|<红字单据类型>|<红字单据号>。

    蓝字：本币、汇率 1 的销售发票，往来明细上余额不为 0 的行恰好两行（iBVid > 0、每行 ≥ 2）。红字：同一客户、本币、汇率 1
    的已审核应收单（整单行 0）或已审核销售发票（行 > 0），只有一行余额不为 0 且为负，负余额的绝对值不小于蓝字第一行余额 + 1。
    多行红字发票这里不挑（红字一侧同样按整张合并、按行先后分摊，桥代码对称，但测试账套上还没有实测）。都不受审批流控制、没有关联合同，
    日期不晚于今天，本月应收未结账；单号、客户编码只含字母数字和 ._-。
    """
    return f"""SET NOCOUNT ON;
WITH o AS (
  SELECT d.cCoVouchType AS t, d.cCoVouchID AS c, d.cDwCode AS dw, ISNULL(d.iBVid, 0) AS line, SUM({_OPEN}) AS bal,
    MAX(ISNULL(d.cContractID, N'')) AS ct
  FROM dbo.Ar_Detail AS d
  WHERE d.cFlag = N'AR' AND d.cCoVouchType IN (N'26', N'27', N'R0') AND d.iFlag < 3
    AND d.cexch_name = {_HOME} AND ISNULL(d.iExchRate, 0) = 1
  GROUP BY d.cCoVouchType, d.cCoVouchID, d.cDwCode, ISNULL(d.iBVid, 0)
  HAVING SUM({_OPEN}) <> 0
), doc AS (
  SELECT o.t, o.c, o.dw, COUNT(*) AS n, SUM(o.bal) AS tot, MIN(o.bal) AS mn, MAX(o.bal) AS mx, MIN(o.line) AS l1,
    MAX(o.line) AS l2, MAX(o.ct) AS ct
  FROM o GROUP BY o.t, o.c, o.dw
)
SELECT TOP (1) N'ROW:' + b.dw + N'|' + b.t + N'|' + b.c + N'|' + CONVERT(varchar(20), b.l1) + N'|'
  + CONVERT(varchar(20), b.l2) + N'|' + r.t + N'|' + r.c AS v
FROM doc AS b
INNER JOIN doc AS r ON r.dw = b.dw AND r.n = 1 AND r.mx < 0 AND NOT (r.t = b.t AND r.c = b.c)
INNER JOIN dbo.SaleBillVouch AS s ON s.cSBVCode = b.c AND s.cVouchType = b.t AND s.cCusCode = b.dw
WHERE b.t IN (N'26', N'27') AND b.n = 2 AND b.mn >= 2 AND b.l1 > 0 AND b.ct = N'' AND r.ct = N''
  AND -r.tot >= (SELECT o.bal FROM o WHERE o.t = b.t AND o.c = b.c AND o.dw = b.dw AND o.line = b.l1) + 1
  AND ISNULL(s.iswfcontrolled, 0) = 0 AND s.dDate <= CONVERT(date, GETDATE())
  AND LTRIM(RTRIM(ISNULL(s.cVerifier, N''))) <> N''
  AND ((r.t = N'R0' AND r.l1 = 0 AND EXISTS (SELECT 1 FROM dbo.Ap_Vouch AS v WHERE v.cFlag = N'AR' AND v.cVouchType = r.t
      AND v.cVouchID = r.c AND v.cDwCode = r.dw AND LTRIM(RTRIM(ISNULL(v.cCheckMan, N''))) <> N''))
    OR (r.t IN (N'26', N'27') AND r.l1 > 0 AND EXISTS (SELECT 1 FROM dbo.SaleBillVouch AS x WHERE x.cVouchType = r.t
      AND x.cSBVCode = r.c AND x.cCusCode = r.dw AND LTRIM(RTRIM(ISNULL(x.cVerifier, N''))) <> N'')))
  AND LEN(b.dw) <= 20 AND b.dw NOT LIKE N'%[^0-9A-Za-z._-]%'
  AND LEN(b.c) <= 30 AND b.c NOT LIKE N'%[^0-9A-Za-z._-]%' AND LEN(r.c) <= 30 AND r.c NOT LIKE N'%[^0-9A-Za-z._-]%'
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Vouch AS v WHERE v.cFlag = N'AR' AND v.cVouchType = r.t AND v.cVouchID = r.c
    AND (ISNULL(v.IsWfControlled, 0) <> 0 OR v.dVouchDate > CONVERT(date, GETDATE())))
  AND NOT EXISTS (SELECT 1 FROM dbo.SaleBillVouch AS x WHERE x.cVouchType = r.t AND x.cSBVCode = r.c
    AND (ISNULL(x.iswfcontrolled, 0) <> 0 OR x.dDate > CONVERT(date, GETDATE())))
  AND NOT EXISTS (SELECT 1 FROM dbo.GL_mend AS m WHERE m.iyear = YEAR(GETDATE()) AND m.iperiod = MONTH(GETDATE())
    AND ISNULL(m.bflag_AR, 0) <> 0)
ORDER BY b.c DESC, r.c;
"""


def red_multi_state_sql(dw: str, blue: tuple[str, str], lines: tuple[int, int], red: tuple[str, str]) -> str:
    """一行：<蓝字合计余额>|<第一行余额>|<第二行余额>|<红字合计余额>|<蓝字上的 9N 行数>|<蓝字余额为负的行数>|
    <红字应收单表头余额 Ap_Vouch.iRAmount_f（红字是发票时为 0）>。"""
    btype, bcode, dw = _doc(blue[0], blue[1], dw)
    rtype, rcode, _dw = _doc(red[0], red[1], dw)
    first, second = (_id(value) for value in lines)

    def where(vtype: str, code: str) -> str:
        return (
            f"d.cFlag = N'AR' AND d.iFlag < 3 AND d.cCoVouchType = N'{vtype}' AND d.cCoVouchID = N'{code}'"
            f" AND d.cDwCode = N'{dw}'"
        )

    def one(vtype: str, code: str, extra: str = "") -> str:
        total = f"ISNULL((SELECT SUM({_OPEN}) FROM dbo.Ar_Detail AS d WHERE {where(vtype, code)}{extra}), 0)"
        return f"CONVERT(varchar(40), CONVERT(decimal(28, 2), {total}))"

    rows = (
        "(SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE d.cFlag = N'AR' AND d.cProcStyle = N'9N'"
        f" AND d.cCoVouchType = N'{btype}' AND d.cCoVouchID = N'{bcode}')"
    )
    negative = (
        f"(SELECT COUNT(*) FROM (SELECT ISNULL(d.iBVid, 0) AS l FROM dbo.Ar_Detail AS d WHERE {where(btype, bcode)}"
        f" GROUP BY ISNULL(d.iBVid, 0) HAVING SUM({_OPEN}) < 0) AS n)"
    )
    head = (
        "ISNULL((SELECT SUM(ISNULL(v.iRAmount_f, 0)) FROM dbo.Ap_Vouch AS v WHERE v.cFlag = N'AR'"
        f" AND v.cVouchType = N'{rtype}' AND v.cVouchID = N'{rcode}'), 0)"
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + " + one(btype, bcode)
        + " + N'|' + " + one(btype, bcode, f" AND d.iBVid = {first}")
        + " + N'|' + " + one(btype, bcode, f" AND d.iBVid = {second}")
        + " + N'|' + " + one(rtype, rcode)
        + f" + N'|' + CONVERT(varchar(12), {rows}) + N'|' + CONVERT(varchar(12), {negative})"
        + f" + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 2), {head})) AS v;\n"
    )


def red_multi_samples() -> list[tuple[str, str]]:
    state = red_multi_state_sql("C900001", ("26", "SOZP0000000001"), (300, 301), ("R0", "YS0000000001"))
    return [("red-multi-pick", red_multi_pick_sql()), ("red-multi-state", state)]
