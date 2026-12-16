"""正负混行销售发票与采购发票现场造票、比对与清理 SQL（供 arap_gl_edit_mixed 使用）。"""

from __future__ import annotations


def mixed_sale_ref_sql() -> str:
    """挑一张已由 U8 制单的同存货正负混行蓝字销售发票，返回 SBVID|cPZid|cInvCode。"""
    return """SET NOCOUNT ON;
WITH s AS (
    SELECT b.SBVID, COUNT(*) AS lines, COUNT(DISTINCT b.cInvCode) AS invs,
           SUM(CASE WHEN ISNULL(b.iNatSum, 0) > 0 THEN 1 ELSE 0 END) AS pos,
           SUM(CASE WHEN ISNULL(b.iNatSum, 0) < 0 THEN 1 ELSE 0 END) AS neg,
           SUM(ISNULL(b.iNatSum, 0)) AS net_sum,
           MIN(b.cInvCode) AS inv
    FROM dbo.SaleBillVouchs AS b
    GROUP BY b.SBVID
)
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.SBVID) + N'|' + d.cPZid + N'|' + s.inv AS v
FROM dbo.SaleBillVouch AS h
JOIN s ON s.SBVID = h.SBVID
JOIN dbo.Ar_Detail AS d ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode AND d.cProcStyle = d.cVouchType
WHERE s.invs = 1 AND s.pos >= 1 AND s.neg >= 1 AND s.net_sum <> 0
  AND ISNULL(h.bReturnFlag, 0) = 0 AND ISNULL(h.bFirst, 0) = 0
  AND ISNULL(h.cChecker, N'') <> N'' AND ISNULL(h.cInvalider, N'') = N''
  AND d.cFlag = N'AR' AND ISNULL(d.cPZid, N'') LIKE N'AR%'
  AND h.cexch_name = (SELECT TOP 1 cexch_name FROM dbo.foreigncurrency WHERE iotherused = -1)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cPZid = d.cPZid AND x.cVouchID <> h.cSBVCode)
  AND NOT EXISTS (SELECT 1 FROM dbo.Ar_Detail AS x WHERE x.cVouchType = h.cVouchType AND x.cVouchID = h.cSBVCode AND x.cProcStyle = N'XJ')
ORDER BY s.lines ASC, h.SBVID DESC;
"""


def sibling_inv_sql(inv_code: str) -> str:
    """挑一个与参考存货同存货分类、可销售、无批次保质期序列号的不同存货编码。"""
    inv = inv_code.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + i.cInvCode AS v
FROM dbo.Inventory AS i
WHERE i.cInvCode <> N'{inv}' AND i.bSale = 1 AND i.dEDate IS NULL
  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0
  AND ISNULL(i.bTrack, 0) = 0 AND ISNULL(i.bSerial, 0) = 0
  AND i.cInvCCode = (SELECT TOP 1 cInvCCode FROM dbo.Inventory WHERE cInvCode = N'{inv}')
ORDER BY i.cInvCode;
"""


def clone_sale_invoice_sql(ref_sbv: int, day: str, tag: str, ret_flag: int) -> str:
    """按参考销售发票表头与全部表体克隆一张未应收审核的测试发票，返回新 SBVID。"""
    t = tag.replace("'", "''")
    d = day.replace("'", "''")
    return f"""SET NOCOUNT ON;
DECLARE @ref int = {int(ref_sbv)};
DECLARE @sbv int = (SELECT ISNULL(MAX(SBVID), 1000000000) + 1 FROM dbo.SaleBillVouch);
DECLARE @aid int = (SELECT ISNULL(MAX(AutoID), 1000000000) FROM dbo.SaleBillVouchs);
DECLARE @code nvarchar(30) = N'{t}' + CONVERT(varchar(10), @sbv);
DECLARE @day datetime = CONVERT(datetime, CONVERT(date, N'{d}', 23));

INSERT INTO dbo.SaleBillVouch (
    SBVID, cSBVCode, cVouchType, cSTCode, dDate, cRdCode, cDepCode, cPersonCode, cCusCode,
    cPayCode, cSCCode, cCusName, cMemo, cexch_name, iExchRate, iTaxRate, bReturnFlag,
    cMaker, cChecker, cVerifier, dverifydate, cInvalider, bFirst, iVTid, cBusType,
    bCredit, dCreditStart, dGatheringDate, cGatheringPlan, iverifystate, iswfcontrolled
)
SELECT
    @sbv, @code, cVouchType, cSTCode, @day, cRdCode, cDepCode, cPersonCode, cCusCode,
    cPayCode, cSCCode, cCusName, N'{t}', cexch_name, iExchRate, iTaxRate, {int(ret_flag)},
    cMaker, cChecker, NULL, NULL, NULL, 0, iVTid, cBusType,
    bCredit, @day, @day, cGatheringPlan, 0, 0
FROM dbo.SaleBillVouch WHERE SBVID = @ref;

INSERT INTO dbo.SaleBillVouchs (
    SBVID, AutoID, cWhCode, cInvCode, iQuantity, iNum, iQuotedPrice, iUnitPrice, iTaxUnitPrice,
    iMoney, iTax, iSum, iDisCount, iNatUnitPrice, iNatMoney, iNatTax, iNatSum, iNatDisCount,
    iTaxRate, bQANeedCheck, bQAUrgency, bcosting, cInvName, cItemCode, cItem_class, cItemName,
    iRowNo, iTB, bSettleAll, iDLsID
)
SELECT
    @sbv, @aid + ROW_NUMBER() OVER (ORDER BY AutoID), cWhCode, cInvCode, iQuantity, iNum, iQuotedPrice, iUnitPrice, iTaxUnitPrice,
    iMoney, iTax, iSum, iDisCount, iNatUnitPrice, iNatMoney, iNatTax, iNatSum, iNatDisCount,
    iTaxRate, bQANeedCheck, bQAUrgency, bcosting, cInvName, cItemCode, cItem_class, cItemName,
    iRowNo, iTB, bSettleAll, 0
FROM dbo.SaleBillVouchs WHERE SBVID = @ref;

SELECT N'ROW:' + CONVERT(varchar(20), @sbv) AS v;
"""


def clone_sale_netzero_sql(ref_sbv: int, inv1: str, inv2: str, day: str, tag: str) -> str:
    """按参考发票表头造一张不同存货净零（-100/+100，-1000/+1000）的混行测试发票，返回新 SBVID。"""
    i1 = inv1.replace("'", "''")
    i2 = inv2.replace("'", "''")
    t = tag.replace("'", "''")
    d = day.replace("'", "''")
    return f"""SET NOCOUNT ON;
DECLARE @ref int = {int(ref_sbv)};
DECLARE @sbv int = (SELECT ISNULL(MAX(SBVID), 1000000000) + 1 FROM dbo.SaleBillVouch);
DECLARE @aid int = (SELECT ISNULL(MAX(AutoID), 1000000000) FROM dbo.SaleBillVouchs);
DECLARE @code nvarchar(30) = N'{t}' + CONVERT(varchar(10), @sbv);
DECLARE @day datetime = CONVERT(datetime, CONVERT(date, N'{d}', 23));
DECLARE @n1 nvarchar(255) = (SELECT TOP 1 cInvName FROM dbo.Inventory WHERE cInvCode = N'{i1}');
DECLARE @n2 nvarchar(255) = (SELECT TOP 1 cInvName FROM dbo.Inventory WHERE cInvCode = N'{i2}');

INSERT INTO dbo.SaleBillVouch (
    SBVID, cSBVCode, cVouchType, cSTCode, dDate, cRdCode, cDepCode, cPersonCode, cCusCode,
    cPayCode, cSCCode, cCusName, cMemo, cexch_name, iExchRate, iTaxRate, bReturnFlag,
    cMaker, cChecker, cVerifier, dverifydate, cInvalider, bFirst, iVTid, cBusType,
    bCredit, dCreditStart, dGatheringDate, cGatheringPlan, iverifystate, iswfcontrolled
)
SELECT
    @sbv, @code, cVouchType, cSTCode, @day, cRdCode, cDepCode, cPersonCode, cCusCode,
    cPayCode, cSCCode, cCusName, N'{t}', cexch_name, iExchRate, iTaxRate, 0,
    cMaker, cChecker, NULL, NULL, NULL, 0, iVTid, cBusType,
    bCredit, @day, @day, cGatheringPlan, 0, 0
FROM dbo.SaleBillVouch WHERE SBVID = @ref;

INSERT INTO dbo.SaleBillVouchs (
    SBVID, AutoID, cWhCode, cInvCode, iQuantity, iNum, iQuotedPrice, iUnitPrice, iTaxUnitPrice,
    iMoney, iTax, iSum, iDisCount, iNatUnitPrice, iNatMoney, iNatTax, iNatSum, iNatDisCount,
    iTaxRate, bQANeedCheck, bQAUrgency, bcosting, cInvName, cItemCode, cItem_class, cItemName,
    iRowNo, iTB, bSettleAll, iDLsID
)
SELECT TOP (1)
    @sbv, @aid + 1, cWhCode, N'{i1}', -100, NULL, iQuotedPrice, 10.00, 11.30,
    -1000.00, -130.00, -1130.00, 0, 10.00, -1000.00, -130.00, -1130.00, 0,
    13.00, 0, 0, 1, @n1, N'{i1}', N'ch', @n1, 1, 0, 0, 0
FROM dbo.SaleBillVouchs WHERE SBVID = @ref ORDER BY AutoID;

INSERT INTO dbo.SaleBillVouchs (
    SBVID, AutoID, cWhCode, cInvCode, iQuantity, iNum, iQuotedPrice, iUnitPrice, iTaxUnitPrice,
    iMoney, iTax, iSum, iDisCount, iNatUnitPrice, iNatMoney, iNatTax, iNatSum, iNatDisCount,
    iTaxRate, bQANeedCheck, bQAUrgency, bcosting, cInvName, cItemCode, cItem_class, cItemName,
    iRowNo, iTB, bSettleAll, iDLsID
)
SELECT TOP (1)
    @sbv, @aid + 2, cWhCode, N'{i2}', 100, NULL, iQuotedPrice, 10.00, 11.30,
    1000.00, 130.00, 1130.00, 0, 10.00, 1000.00, 130.00, 1130.00, 0,
    13.00, 0, 0, 1, @n2, N'{i2}', N'ch', @n2, 2, 0, 0, 0
FROM dbo.SaleBillVouchs WHERE SBVID = @ref ORDER BY AutoID;

SELECT N'ROW:' + CONVERT(varchar(20), @sbv) AS v;
"""


def delete_cloned_sale_sql(sbv: int) -> str:
    """删除克隆的测试销售发票（已在桥取消制单并应收弃审）。"""
    return f"""SET NOCOUNT ON;
DELETE FROM dbo.SaleBillVouchs WHERE SBVID = {int(sbv)};
DELETE FROM dbo.SaleBillVouch WHERE SBVID = {int(sbv)};
SELECT N'ROW:1' AS v;
"""


def voucher_lines_sql(pz_id: str) -> str:
    """读取凭证分录的关键列（按 inid 排序），用于与 U8 样本逐行比对。"""
    pz = pz_id.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT
    N'ROW:' + CONVERT(varchar(12), inid)
    + N'|' + ISNULL(ccode, N'')
    + N'|' + CONVERT(varchar(30), CONVERT(decimal(28, 2), ISNULL(md, 0)))
    + N'|' + CONVERT(varchar(30), CONVERT(decimal(28, 2), ISNULL(mc, 0)))
    + N'|' + CONVERT(varchar(30), CONVERT(decimal(28, 4), ISNULL(nc_s, 0)))
    + N'|' + ISNULL(citem_id, N'')
    + N'|' + CONVERT(varchar(4), ISNULL(bvalueedit, 0))
    + N'|' + ISNULL(ccodecontrol, N'') AS v
FROM dbo.GL_accvouch
WHERE coutno_id = N'{pz}'
ORDER BY inid;
"""


def ar_detail_state_sql(pz_id: str) -> str:
    """读取 Ar_Detail 回写状态：ino_id|has_sign|has_no|has_seq|has_dpz|has_digest。"""
    pz = pz_id.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT
    N'ROW:' + CONVERT(varchar(12), ISNULL(ino_id, -1))
    + N'|' + CASE WHEN ISNULL(cGLSign, N'') <> N'' THEN N'1' ELSE N'0' END
    + N'|' + CASE WHEN ISNULL(iGLno_id, 0) > 0 THEN N'1' ELSE N'0' END
    + N'|' + CASE WHEN ISNULL(isignseq, 0) > 0 THEN N'1' ELSE N'0' END
    + N'|' + CASE WHEN dPZDate IS NOT NULL THEN N'1' ELSE N'0' END
    + N'|' + CASE WHEN ISNULL(cDigest, N'') <> N'' THEN N'1' ELSE N'0' END AS v
FROM dbo.Ar_Detail
WHERE cPZid = N'{pz}' AND iFlag = 0
ORDER BY Auto_ID;
"""


def mixed_ap_ref_sql() -> str:
    """挑一张账套里已由 U8 制单的正负混行采购发票，返回 PBVID|cPZid。"""
    return """SET NOCOUNT ON;
WITH s AS (
    SELECT PBVID,
           SUM(CASE WHEN ISNULL(iSum, 0) > 0 THEN 1 ELSE 0 END) AS pos,
           SUM(CASE WHEN ISNULL(iSum, 0) < 0 THEN 1 ELSE 0 END) AS neg
    FROM dbo.PurBillVouchs GROUP BY PBVID
)
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.PBVID) + N'|' + d.cPZid AS v
FROM dbo.PurBillVouch AS h
JOIN s ON s.PBVID = h.PBVID
JOIN dbo.Ap_Detail AS d ON d.cVouchType = h.cPBVBillType AND d.cVouchID = h.cPBVCode AND d.cProcStyle = d.cVouchType
WHERE s.pos >= 1 AND s.neg >= 1 AND ISNULL(h.bFirst, 0) = 0
  AND ISNULL(h.cVerifier, N'') <> N'' AND d.cFlag = N'AP' AND ISNULL(d.cPZid, N'') LIKE N'AP%'
  AND NOT EXISTS (SELECT 1 FROM dbo.Ap_Detail AS x WHERE x.cPZid = d.cPZid AND x.cVouchID <> h.cPBVCode)
ORDER BY h.PBVID DESC;
"""


def clone_ap_mixed_sql(ref_pbv: int, day: str, tag: str) -> str:
    """从参考混行采购发票克隆 1 正 1 负两行未应付审核的测试采购发票，返回新 PBVID。"""
    t = tag.replace("'", "''")
    d = day.replace("'", "''")
    return f"""SET NOCOUNT ON;
DECLARE @ref int = {int(ref_pbv)};
DECLARE @pbv int = (SELECT ISNULL(MAX(PBVID), 1000000000) + 1 FROM dbo.PurBillVouch);
DECLARE @aid int = (SELECT ISNULL(MAX(ID), 1000000000) FROM dbo.PurBillVouchs);
DECLARE @code nvarchar(30) = N'{t}' + CONVERT(varchar(10), @pbv);
DECLARE @day datetime = CONVERT(datetime, CONVERT(date, N'{d}', 23));

INSERT INTO dbo.PurBillVouch (
    PBVID, cPBVBillType, cPBVCode, cPTCode, dPBVDate, dSDate, dGatheringDate,
    cVenCode, cUnitCode, cDepCode, cPersonCode, cexch_name, cExchRate, iPBVTaxRate,
    cPBVMemo, cPBVMaker, cPBVVerifier, cVerifier, dverifydate, bNegative, bOriginal,
    bFirst, iVTid, cBusType
)
SELECT
    @pbv, cPBVBillType, @code, cPTCode, @day, @day, @day,
    cVenCode, ISNULL(cUnitCode, cVenCode), cDepCode, cPersonCode, cexch_name, cExchRate, iPBVTaxRate,
    N'{t}', cPBVMaker, NULL, cVerifier, @day, 0, 0,
    0, iVTid, cBusType
FROM dbo.PurBillVouch WHERE PBVID = @ref;

INSERT INTO dbo.PurBillVouchs (
    ID, PBVID, cInvCode, iPBVQuantity, iOriCost, iOriMoney, iOriTaxPrice, iOriSum,
    iCost, iMoney, iTaxPrice, iSum, iTaxRate, iOriTaxCost
)
SELECT
    @aid + ROW_NUMBER() OVER (ORDER BY x.ord), @pbv, x.cInvCode, x.iPBVQuantity, x.iOriCost, x.iOriMoney, x.iOriTaxPrice, x.iOriSum,
    x.iCost, x.iMoney, x.iTaxPrice, x.iSum, x.iTaxRate, x.iOriTaxCost
FROM (
    SELECT TOP 1 1 AS ord, cInvCode, iPBVQuantity, iOriCost, iOriMoney, iOriTaxPrice, iOriSum, iCost, iMoney, iTaxPrice, iSum, iTaxRate, iOriTaxCost
    FROM dbo.PurBillVouchs WHERE PBVID = @ref AND ISNULL(iSum, 0) > 0 ORDER BY ID
    UNION ALL
    SELECT TOP 1 2 AS ord, cInvCode, iPBVQuantity, iOriCost, iOriMoney, iOriTaxPrice, iOriSum, iCost, iMoney, iTaxPrice, iSum, iTaxRate, iOriTaxCost
    FROM dbo.PurBillVouchs WHERE PBVID = @ref AND ISNULL(iSum, 0) < 0 ORDER BY ID
) AS x;

SELECT N'ROW:' + CONVERT(varchar(20), @pbv) AS v;
"""


def delete_cloned_ap_sql(pbv: int) -> str:
    """删除克隆的测试采购发票。"""
    return f"""SET NOCOUNT ON;
DELETE FROM dbo.PurBillVouchs WHERE PBVID = {int(pbv)};
DELETE FROM dbo.PurBillVouch WHERE PBVID = {int(pbv)};
SELECT N'ROW:1' AS v;
"""


def ap_detail_ino_bad_sql(pz_id: str) -> str:
    """核对混行采购发票制单后 Ap_Detail 原始行 ino_id 均指向对应 AP 分录（0 为通过）。"""
    pz = pz_id.replace("'", "''")
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(12), COUNT(*)) AS v
FROM dbo.Ap_Detail AS d
LEFT JOIN dbo.GL_accvouch AS g ON g.coutno_id = d.cPZid AND g.inid = d.ino_id
WHERE d.cPZid = N'{pz}' AND d.iFlag = 0
  AND (ISNULL(d.ino_id, 0) <= 0 OR g.inid IS NULL OR UPPER(ISNULL(g.ccode, N'')) <> UPPER(ISNULL(d.cCode, N'')));
"""
