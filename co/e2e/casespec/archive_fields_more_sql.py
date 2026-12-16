"""客户资质字段、固定资产卡片扩展字段、费用项目与应付票据拒绝回归用例的只读 SQL。"""

from __future__ import annotations

from co.e2e.casespec.stock_plus_sql import safe_lot


def cus_qual_pick_sql() -> str:
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(c.cCusCode)) + N'|' + LTRIM(RTRIM(v.cVenCode)) AS v
FROM dbo.Customer AS c
CROSS JOIN (SELECT TOP (1) cVenCode FROM dbo.Vendor WHERE dEndDate IS NULL ORDER BY cVenCode) AS v
WHERE c.dEndDate IS NULL
ORDER BY c.cCusCode;
"""


def cus_qual_read_sql(code: str) -> str:
    c = safe_lot(code)
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + ISNULL(LTRIM(RTRIM(cPrimaryVen)), N'') + N'|'
  + CONVERT(varchar(5), ISNULL(bLicenceDate, 0)) + N'|'
  + ISNULL(CONVERT(varchar(10), dLicenceSDate, 23), N'') + N'|'
  + ISNULL(CONVERT(varchar(10), dLicenceEDate, 23), N'') + N'|'
  + ISNULL(LTRIM(RTRIM(cCusGSPAuthNo)), N'') AS v
FROM dbo.Customer WHERE cCusCode = N'{c}';
"""


def exp_class_pick_sql() -> str:
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(cExpCCode)) AS v
FROM dbo.ExpItemClass WHERE ISNULL(bExpCEnd, 1) = 1 ORDER BY cExpCCode;
"""


def exp_in_use_pick_sql() -> str:
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(e.cExpCode)) AS v
FROM dbo.ExpenseItem AS e
WHERE EXISTS (SELECT 1 FROM dbo.ExpenseVouchs AS x WHERE x.cExpCode = e.cExpCode)
   OR EXISTS (SELECT 1 FROM dbo.Ap_Vouchs AS a WHERE a.cExpCode = e.cExpCode)
ORDER BY e.cExpCode;
"""


def fa_card_pick_sql() -> str:
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(c.sCardNum)) + N'|' + LTRIM(RTRIM(ISNULL(v.cVenCode, N''))) AS v
FROM dbo.fa_Cards AS c
OUTER APPLY (SELECT TOP (1) cVenCode FROM dbo.Vendor WHERE dEndDate IS NULL ORDER BY cVenCode) AS v
WHERE c.dDisposeDate IS NULL AND ISNULL(LTRIM(RTRIM(c.sLockedBy)), N'') = N''
ORDER BY c.sCardID DESC;
"""


def archive_fields_more_samples() -> list[tuple[str, str]]:
    return [
        ("arc_more_cus_qual_pick", cus_qual_pick_sql()),
        ("arc_more_cus_qual_read", cus_qual_read_sql("C900001")),
        ("arc_more_exp_class_pick", exp_class_pick_sql()),
        ("arc_more_exp_in_use_pick", exp_in_use_pick_sql()),
        ("arc_more_fa_card_pick", fa_card_pick_sql()),
    ]
