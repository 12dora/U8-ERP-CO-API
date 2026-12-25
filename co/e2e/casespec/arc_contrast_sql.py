"""发运方式、付款条件和对照表档案用例（arc_contrast）的挑选 SQL。标识符是常量；每条输出一行 ROW:<值>|<值>，挑不到就没有 ROW 行。"""

from __future__ import annotations

_ALNUM = "NOT LIKE N'%[^0-9A-Za-z]%'"
def _free(table: str, key: str, codes: tuple[str, ...]) -> str:
    values = ", ".join(f"({i}, N'{code}')" for i, code in enumerate(codes))
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + c.code AS v FROM (VALUES {values}) AS c(n, code)
WHERE NOT EXISTS (SELECT 1 FROM dbo.{table} AS x WHERE x.{key} = c.code)
ORDER BY c.n;
"""


def _voucher_rd() -> str:
    # 还没有对照的单据业务类型（字典 VouchTypeDic_Lang）+ 末级收类别 + 末级发类别。
    rd = """(SELECT TOP (1) LTRIM(RTRIM(cRdCode)) AS code FROM dbo.Rd_Style
  WHERE bRdEnd = 1 AND bRdFlag = {flag} AND LTRIM(RTRIM(cRdCode)) NOT LIKE N'%[^0-9A-Za-z]%' ORDER BY cRdCode)"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + c.code + N'|' + i.code + N'|' + o.code AS v
FROM (SELECT LTRIM(RTRIM(cVBTID)) AS code FROM dbo.VouchTypeDic_Lang WHERE cVBTID {_ALNUM}) AS c
CROSS JOIN {rd.format(flag=1)} AS i
CROSS JOIN {rd.format(flag=0)} AS o
WHERE NOT EXISTS (SELECT 1 FROM dbo.VouchRdContrapose AS x WHERE x.cVBTID = c.code)
ORDER BY c.code;
"""


def _inventory_position() -> str:
    # 还没有货位对照的存货 + 两个末级货位。
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + i.code + N'|' + p.a + N'|' + p.b AS v
FROM (SELECT TOP (1) LTRIM(RTRIM(v.cInvCode)) AS code FROM dbo.Inventory AS v
      WHERE LTRIM(RTRIM(v.cInvCode)) {_ALNUM}
        AND NOT EXISTS (SELECT 1 FROM dbo.InvPosContrapose AS x WHERE x.cInvCode = v.cInvCode)
      ORDER BY v.cInvCode) AS i
CROSS JOIN (SELECT MIN(LTRIM(RTRIM(cPosCode))) AS a, MAX(LTRIM(RTRIM(cPosCode))) AS b FROM dbo.Position
      WHERE bPosEnd = 1 AND LTRIM(RTRIM(cPosCode)) {_ALNUM} HAVING COUNT(*) >= 2) AS p;
"""


_PICKS = {
    "shipping_choice": lambda: _free("ShippingChoice", "cSCCode", ("Z9", "Z8", "Z7", "Z6", "ZZ")),
    "pay_condition": lambda: _free("PayCondition", "cPayCode", ("ZZ9", "ZZ8", "ZZ7", "ZZ6", "ZZZ")),
    "voucher_rd_style": _voucher_rd,
    "inventory_position": _inventory_position,
}


def arc_contrast_pick_sql(archive: str) -> str:
    if archive not in _PICKS:
        raise ValueError("未知的挑选 " + archive)
    return _PICKS[archive]()
