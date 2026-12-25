"""来料检验链（qm_chain）的挑档案与回读 SQL。只读；主键只接受正整数（safe_id）再拼进 SQL。"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.qm_write_sql import _SAFE, _checker, _scheme


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({expr}, 0)))"


def source_sql() -> str:
    """建采购订单要的档案，取自最近一张要来料检验存货的普通采购订单（不管是否已到货）：
    供应商|部门|采购类型|存货|仓库（不管货位）|检验方案编码|检验员编码。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1)
  N'ROW:' + LTRIM(RTRIM(m.cVenCode)) + N'|' + LTRIM(RTRIM(m.cDepCode)) + N'|' + LTRIM(RTRIM(m.cPTCode))
  + N'|' + LTRIM(RTRIM(d.cInvCode)) + N'|' + wh.code + N'|' + pr.code + N'|' + ps.code AS v
FROM dbo.PO_Pomain AS m
JOIN dbo.PO_Podetails AS d ON d.POID = m.POID
JOIN dbo.Inventory AS i ON i.cInvCode = d.cInvCode
JOIN dbo.Vendor AS n ON n.cVenCode = m.cVenCode
CROSS APPLY (
  SELECT TOP (1) LTRIM(RTRIM(w.cWhCode)) AS code
  FROM dbo.Warehouse AS w
  WHERE ISNULL(w.bFreeze, 0) = 0 AND ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bProxyWh, 0) = 0
    AND LTRIM(RTRIM(w.cWhCode)) {_SAFE}
  ORDER BY (SELECT COUNT(*) FROM dbo.RdRecord01 AS r WHERE r.cWhCode = w.cWhCode) DESC, w.cWhCode
) AS wh
{_scheme("QM03", "d.cInvCode")}
{_checker("m.cDepCode")}
WHERE LTRIM(RTRIM(ISNULL(m.cVerifier, N''))) <> N''
  AND m.cBusType = N'普通采购' AND ISNULL(m.cPTCode, N'') <> N''
  AND n.dEndDate IS NULL AND i.dEDate IS NULL
  AND i.bPropertyCheck = 1 AND ISNULL(i.iGroupType, 0) = 0
  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0
  AND ISNULL(i.bFree1, 0) = 0 AND ISNULL(i.bFree2, 0) = 0
ORDER BY m.POID DESC, d.ID;
"""


def details_sql(check: str) -> str:
    """每行一条合并明细：<AUTOID>|<到货行>|<累计入库>|<入库完毕>，按 AUTOID。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), m.AUTOID) + N'|' + CONVERT(varchar(20), m.SOURCEAUTOID)"
        f" + N'|' + {_qty('m.FSUMQUANTITY')} + N'|' + CONVERT(varchar(5), CONVERT(int, ISNULL(m.BPUINFLAG, 0))) AS v\n"
        f"FROM dbo.QMMergeCheckDetail AS m WHERE m.ID = {safe_id(check)} ORDER BY m.AUTOID;\n"
    )


def levels_sql(check: str, arrivals: list[str]) -> str:
    """一行：<检验单累计入库>|<检验单入库完毕>，再按到货行每条接 |<fValidInQuan>|<订单行 freceivedqty>。"""
    ref = safe_id(check)
    parts = [
        _qty(f"(SELECT MAX(q.FsumQuantity) FROM dbo.QMCHECKVOUCHER AS q WHERE q.ID = {ref})"),
        f"CONVERT(varchar(5), (SELECT MAX(CONVERT(int, ISNULL(q.BPUINFLAG, 0))) FROM dbo.QMCHECKVOUCHER AS q WHERE q.ID = {ref}))",
    ]
    for line in arrivals:
        at = f"FROM dbo.PU_ArrivalVouchs AS a JOIN dbo.PO_Podetails AS d ON d.ID = a.iPOsID WHERE a.Autoid = {safe_id(line)}"
        parts += [_qty(f"(SELECT MAX(a.fValidInQuan) {at})"), _qty(f"(SELECT MAX(d.freceivedqty) {at})")]
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + "\n  + N'|' + ".join(parts) + " AS v;\n"


def receipt_sql(receipt: str) -> str:
    """每行一条入库行：<AutoID>|<imergecheckautoid>|<检验单>|<到货行>|<订单行与到货行一致 1/0>|<数量>，按 AutoID。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) + N'|' + CONVERT(varchar(20), ISNULL(b.imergecheckautoid, 0))
  + N'|' + CONVERT(varchar(20), ISNULL(b.iCheckIdBaks, 0)) + N'|' + CONVERT(varchar(20), ISNULL(b.iArrsId, 0))
  + N'|' + CASE WHEN a.iPOsID = b.iPOsID AND a.iPOsID > 0 THEN N'1' ELSE N'0' END
  + N'|' + {_qty('b.iQuantity')} AS v
FROM dbo.rdrecords01 AS b LEFT JOIN dbo.PU_ArrivalVouchs AS a ON a.Autoid = b.iArrsId
WHERE b.ID = {safe_id(receipt)} ORDER BY b.AutoID;
"""


def qm_chain_samples() -> list[tuple[str, str]]:
    return [
        ("qm-chain-source", source_sql()),
        ("qm-chain-details", details_sql("200")),
        ("qm-chain-levels", levels_sql("200", ["100", "101"])),
        ("qm-chain-receipt", receipt_sql("300")),
    ]
