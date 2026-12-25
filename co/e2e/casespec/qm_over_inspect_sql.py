"""产品报检单超订单数量用例（qm_over_inspect）的挑单、选项与回读 SQL。"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id

_TYPE = "cSysID = N'QM' AND cName = N'iProInspectControlType'"


def over_option_sql() -> str:
    """一行：<产品报检控制方式>|<按生产订单控制 1/0>。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + ISNULL(MAX(CASE WHEN cName = N'iProInspectControlType' THEN LTRIM(RTRIM(cValue)) END), N'')"
        " + N'|' + MAX(CASE WHEN cName = N'bControledByMOQty' AND cValue IN (N'True', N'1') THEN N'1' ELSE N'0' END) AS v\n"
        "FROM dbo.AccInformation WHERE cSysID = N'QM' AND cName IN (N'iProInspectControlType', N'bControledByMOQty');\n"
    )


def over_option_set_sql(value: str) -> str:
    """改产品报检控制方式（0 不检查、1 提示不控制、2 严格控制）；一行：<改动行数>。"""
    if value not in ("0", "1", "2"):
        raise ValueError("产品报检控制方式只能是 0、1、2")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.AccInformation SET cValue = N'{value}' WHERE {_TYPE};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


_CARD = "CardNumber = N'QM02'"


def hand_sql() -> str:
    """一行：<产品报检单是否允许手工改号 1/0>。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(5), ISNULL(CONVERT(int, bAllowHandWork), 0)) AS v FROM dbo.VoucherNumber WHERE {_CARD};\n"


def hand_set_sql(value: str) -> str:
    """改产品报检单的手工改号选项；一行：<改动行数>。"""
    if value not in ("0", "1"):
        raise ValueError("手工改号选项只能是 0、1")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.VoucherNumber SET bAllowHandWork = {value} WHERE {_CARD};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def serial_sql() -> str:
    """一行：<编号流水的行数>|<流水号合计>。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) + N'|' + CONVERT(varchar(40), ISNULL(SUM(CONVERT(bigint, cNumber)), 0)) AS v\n"
        f"FROM dbo.VoucherHistory WHERE {_CARD};\n"
    )


def code_sql(doc: str) -> str:
    """一行：<单号>|<是否占位号 1/0>。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CINSPECTCODE + N'|' + CASE WHEN CINSPECTCODE LIKE N'T[0-9]%' AND LEN(CINSPECTCODE) = 16 THEN N'1' ELSE N'0' END AS v\n"
        f"FROM dbo.QMINSPECTVOUCHER WHERE ID = {safe_id(doc)};\n"
    )


def over_pick_sql() -> str:
    """已审核、未关闭、要检验、还有剩余可报检的生产订单行：MoId|MoDId|报检后超过订单数量与允许超额的整数数量。"""
    limit = "ISNULL(d.Qty, 0) * (1 + ISNULL(CONVERT(numeric(28,6), i.fInExcess), 0)) - ISNULL(d.DeclaredQty, 0)"
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), d.MoId) + N'|' + CONVERT(varchar(20), d.MoDId)
  + N'|' + CONVERT(varchar(20), CONVERT(bigint, FLOOR({limit})) + 1) AS v
FROM dbo.mom_orderdetail AS d
JOIN dbo.Inventory AS i ON i.cInvCode = d.InvCode
WHERE d.Status = 3 AND d.CloseDate IS NULL AND d.QcFlag = 1
  AND ISNULL(d.Qty, 0) - ISNULL(d.DeclaredQty, 0) >= 1
ORDER BY ISNULL(i.fInExcess, 0), d.MoDId DESC;
"""


def declared_sql(line: str) -> str:
    """一行：<累计报检数量>|<是否超过订单数量 1/0>。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(DeclaredQty, 0)))"
        " + N'|' + CASE WHEN ISNULL(DeclaredQty, 0) > ISNULL(Qty, 0) THEN N'1' ELSE N'0' END AS v\n"
        f"FROM dbo.mom_orderdetail WHERE MoDId = {safe_id(line)};\n"
    )


def qm_over_inspect_samples() -> list[tuple[str, str]]:
    return [
        ("qm-over-option", over_option_sql()),
        ("qm-over-option-set", over_option_set_sql("2")),
        ("qm-over-pick", over_pick_sql()),
        ("qm-over-declared", declared_sql("100")),
        ("qm-over-hand", hand_sql()),
        ("qm-over-hand-set", hand_set_sql("1")),
        ("qm-over-serial", serial_sql()),
        ("qm-over-code", code_sql("100")),
    ]
