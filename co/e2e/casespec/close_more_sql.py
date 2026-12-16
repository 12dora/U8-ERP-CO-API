"""扩展关闭 / 打开用例（close_more）的挑单与行主键查询。"""

from __future__ import annotations

SA_SEED_SQL = """
SELECT TOP 1
  N'ROW:' + CONVERT(nvarchar(60), c.cCusCode) + N'|'
  + CONVERT(nvarchar(60), d.cDepCode) + N'|'
  + CONVERT(nvarchar(60), st.cSTCode) + N'|'
  + CONVERT(nvarchar(60), w.cWhCode) + N'|'
  + CONVERT(nvarchar(60), i1.cInvCode) + N'|'
  + CONVERT(nvarchar(60), i2.cInvCode)
FROM dbo.Customer AS c
CROSS JOIN (SELECT TOP 1 cDepCode FROM dbo.Department WHERE bDepEnd=1 ORDER BY cDepCode) AS d
CROSS JOIN (SELECT TOP 1 cSTCode FROM dbo.SaleType ORDER BY cSTCode) AS st
CROSS JOIN (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos,0)=0 ORDER BY cWhCode) AS w
CROSS JOIN (
  SELECT TOP 1 cInvCode FROM dbo.Inventory
  WHERE bSale=1 AND ISNULL(bInvBatch,0)=0 AND ISNULL(bSerial,0)=0 AND ISNULL(bFree1,0)=0
    AND ISNULL(bATOModel,0)=0 AND ISNULL(bInvModel,0)=0
  ORDER BY cInvCode
) AS i1
CROSS JOIN (
  SELECT TOP 1 cInvCode FROM dbo.Inventory
  WHERE bSale=1 AND ISNULL(bInvBatch,0)=0 AND ISNULL(bSerial,0)=0 AND ISNULL(bFree1,0)=0
    AND ISNULL(bATOModel,0)=0 AND ISNULL(bInvModel,0)=0
  ORDER BY cInvCode DESC
) AS i2
WHERE i1.cInvCode <> i2.cInvCode
ORDER BY c.cCusCode
"""

PU_SEED_SQL = """
SELECT TOP 1
  N'ROW:' + CONVERT(nvarchar(60), v.cVenCode) + N'|'
  + CONVERT(nvarchar(60), d.cDepCode) + N'|'
  + CONVERT(nvarchar(60), pt.cPTCode) + N'|'
  + CONVERT(nvarchar(60), w.cWhCode) + N'|'
  + CONVERT(nvarchar(60), i1.cInvCode) + N'|'
  + CONVERT(nvarchar(60), i2.cInvCode)
FROM dbo.Vendor AS v
CROSS JOIN (SELECT TOP 1 cDepCode FROM dbo.Department WHERE bDepEnd=1 ORDER BY cDepCode) AS d
CROSS JOIN (SELECT TOP 1 cPTCode FROM dbo.PurchaseType ORDER BY bDefault DESC, cPTCode) AS pt
CROSS JOIN (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos,0)=0 ORDER BY cWhCode) AS w
CROSS JOIN (
  SELECT TOP 1 cInvCode FROM dbo.Inventory
  WHERE bPurchase=1 AND ISNULL(bSelf,0)=0 AND ISNULL(bPropertyCheck,0)=0 AND ISNULL(bInvBatch,0)=0 AND ISNULL(bSerial,0)=0
    AND ISNULL(bFree1,0)=0 AND ISNULL(bATOModel,0)=0 AND ISNULL(bCheckItem,0)=0 AND ISNULL(bInvModel,0)=0
  ORDER BY cInvCode
) AS i1
CROSS JOIN (
  SELECT TOP 1 cInvCode FROM dbo.Inventory
  WHERE bPurchase=1 AND ISNULL(bSelf,0)=0 AND ISNULL(bPropertyCheck,0)=0 AND ISNULL(bInvBatch,0)=0 AND ISNULL(bSerial,0)=0
    AND ISNULL(bFree1,0)=0 AND ISNULL(bATOModel,0)=0 AND ISNULL(bCheckItem,0)=0 AND ISNULL(bInvModel,0)=0
  ORDER BY cInvCode DESC
) AS i2
WHERE i1.cInvCode <> i2.cInvCode
ORDER BY v.cVenCode
"""

ST_SEED_SQL = """
SELECT TOP 1
  N'ROW:' + CONVERT(nvarchar(60), d.cDepCode) + N'|'
  + CONVERT(nvarchar(60), r.cRdCode) + N'|'
  + CONVERT(nvarchar(60), w1.cWhCode) + N'|'
  + CONVERT(nvarchar(60), w2.cWhCode) + N'|'
  + CONVERT(nvarchar(60), i1.cInvCode) + N'|'
  + CONVERT(nvarchar(60), i2.cInvCode)
FROM (SELECT TOP 1 cDepCode FROM dbo.Department WHERE bDepEnd=1 ORDER BY cDepCode) AS d
CROSS JOIN (SELECT TOP 1 cRdCode FROM dbo.Rd_Style WHERE bRdFlag=0 AND bRdEnd=1 ORDER BY cRdCode) AS r
CROSS JOIN (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos,0)=0 ORDER BY cWhCode) AS w1
CROSS JOIN (SELECT TOP 1 cWhCode FROM dbo.Warehouse WHERE ISNULL(bWhPos,0)=0 ORDER BY cWhCode DESC) AS w2
CROSS JOIN (
  SELECT TOP 1 cInvCode FROM dbo.Inventory
  WHERE bPurchase=1 AND ISNULL(bSelf,0)=0 AND ISNULL(bPropertyCheck,0)=0 AND ISNULL(bInvBatch,0)=0 AND ISNULL(bSerial,0)=0
    AND ISNULL(bFree1,0)=0 AND ISNULL(bATOModel,0)=0 AND ISNULL(bCheckItem,0)=0 AND ISNULL(bInvModel,0)=0
  ORDER BY cInvCode
) AS i1
CROSS JOIN (
  SELECT TOP 1 cInvCode FROM dbo.Inventory
  WHERE bPurchase=1 AND ISNULL(bSelf,0)=0 AND ISNULL(bPropertyCheck,0)=0 AND ISNULL(bInvBatch,0)=0 AND ISNULL(bSerial,0)=0
    AND ISNULL(bFree1,0)=0 AND ISNULL(bATOModel,0)=0 AND ISNULL(bCheckItem,0)=0 AND ISNULL(bInvModel,0)=0
  ORDER BY cInvCode DESC
) AS i2
WHERE w1.cWhCode <> w2.cWhCode AND i1.cInvCode <> i2.cInvCode
"""


def two_lines_sql(table: str, fk_col: str, pk_col: str, doc_id: int) -> str:
    if doc_id <= 0:
        raise ValueError("doc_id 须为正整数")
    return (
        f"SELECT N'ROW:' + CONVERT(nvarchar(20), COUNT(*)) + N'|' "
        f"+ CONVERT(nvarchar(20), ISNULL(MIN({pk_col}), 0)) + N'|' "
        f"+ CONVERT(nvarchar(20), ISNULL(MAX({pk_col}), 0)) "
        f"FROM dbo.{table} WHERE {fk_col} = {doc_id}"
    )


def dl_closers_left_sql(dl_id: int) -> str:
    if dl_id <= 0:
        raise ValueError("dl_id 须为正整数")
    return (
        "SELECT N'ROW:' + CONVERT(nvarchar(20), "
        "CASE WHEN NULLIF(LTRIM(RTRIM(ISNULL(h.cCloser, N''))), N'') IS NOT NULL "
        "OR h.dhclosedate IS NOT NULL OR h.dhclosesystime IS NOT NULL THEN 1 ELSE 0 END) + N'|' "
        "+ CONVERT(nvarchar(20), ISNULL((SELECT COUNT(*) FROM dbo.DispatchLists AS b WHERE b.DLID = h.DLID AND ("
        "NULLIF(LTRIM(RTRIM(ISNULL(b.cSCloser, N''))), N'') IS NOT NULL "
        "OR b.dsclosedate IS NOT NULL OR b.dsclosesystime IS NOT NULL)), 0)) "
        f"FROM dbo.DispatchList AS h WHERE h.DLID = {dl_id}"
    )


def close_more_samples() -> list[tuple[str, str]]:
    return [
        ("cm-sa-seed", SA_SEED_SQL),
        ("cm-pu-seed", PU_SEED_SQL),
        ("cm-st-seed", ST_SEED_SQL),
        ("cm-lines", two_lines_sql("DispatchLists", "DLID", "iDLsID", 100)),
        ("cm-dl-closers", dl_closers_left_sql(100)),
    ]
