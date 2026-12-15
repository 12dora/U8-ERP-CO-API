"""发票取消制单连带弃审用例（ar-invoice-unaudit / ap-invoice-unaudit）的挑单与回读 SQL。

标识符都是常量；主键只收正整数，外部业务号只收 AR/AP + 数字。
"""

from __future__ import annotations

import re

from co.e2e.casespec.arap_verify_sql import arv_pu_sql
from co.e2e.casespec.mo_close_sql import safe_id

_PZ = re.compile(r"^(AR|AP)[0-9]{1,20}\Z")


def safe_pz(pz_id: str) -> str:
    if _PZ.fullmatch(pz_id or "") is None:
        raise ValueError("外部业务号不合法")
    return pz_id


def sale_head_sql(inv_id: str) -> str:
    """销售发票的单号、客户编码、本币价税合计：cSBVCode|cCusCode|total。"""
    sid = safe_id(inv_id)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + LTRIM(RTRIM(ISNULL(h.cSBVCode, N''))) + N'|' + LTRIM(RTRIM(ISNULL(h.cCusCode, N''))) + N'|'\n"
        "  + CONVERT(varchar(40), CONVERT(decimal(28,2), ISNULL(s.tot, 0))) AS v\n"
        "FROM dbo.SaleBillVouch AS h\n"
        f"OUTER APPLY (SELECT SUM(ISNULL(b.iNatSum, 0)) AS tot FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = h.SBVID) AS s\n"
        f"WHERE h.SBVID = {sid};\n"
    )


def ar_state_sql(inv_id: str, pz_id: str) -> str:
    """销售发票凭证与应收审核状态：gl行数|ar_detail带pz行数|审核人非空(1/0)|原始明细行数。"""
    sid = safe_id(inv_id)
    pz = safe_pz(pz_id)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:'\n"
        f"  + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.GL_accvouch WHERE coutno_id = N'{pz}')) + N'|'\n"
        f"  + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ar_Detail WHERE cPZid = N'{pz}')) + N'|'\n"
        "  + CONVERT(varchar(1), CASE WHEN LTRIM(RTRIM(ISNULL(h.cVerifier, N''))) <> N'' THEN 1 ELSE 0 END) + N'|'\n"
        "  + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ar_Detail AS d\n"
        "      WHERE d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode AND d.cProcStyle = d.cVouchType)) AS v\n"
        f"FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {sid};\n"
    )


def ar_left_sql(inv_id: str, pz_id: str) -> str:
    """取消制单后残留行数（总账、应收明细、发票表体线索号），0 表示清干净。"""
    sid = safe_id(inv_id)
    pz = safe_pz(pz_id)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(12),\n"
        f"  (SELECT COUNT(*) FROM dbo.GL_accvouch WHERE coutno_id = N'{pz}')\n"
        f"  + (SELECT COUNT(*) FROM dbo.Ar_Detail WHERE cPZid = N'{pz}')\n"
        f"  + (SELECT COUNT(*) FROM dbo.SaleBillVouchs WHERE SBVID = {sid} AND cClue IS NOT NULL)) AS v;\n"
    )


def pick_pu_invoice_sql() -> str:
    """挑一张已采购复核、未应付审核、非现付、未结算、本币、有表体行的采购发票：PBVID|cPBVCode。"""
    # 在 arv_pu_sql 基础上限定本币、有表体行且返回 PBVID|cPBVCode。
    base = arv_pu_sql()
    marker = "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), m.PBVID) AS v"
    if marker not in base:
        raise RuntimeError("arv_pu_sql 写法变了")
    replaced = base.replace(
        marker,
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), m.PBVID) + N'|' + LTRIM(RTRIM(ISNULL(m.cPBVCode, N''))) AS v",
        1,
    )
    extra = (
        "  AND ISNULL(m.cExchRate, 1) = 1\n"
        "  AND EXISTS (SELECT 1 FROM dbo.PurBillVouchs AS b WHERE b.PBVID = m.PBVID AND ISNULL(b.iSum, 0) <> 0)\n"
        "ORDER BY m.PBVID DESC;"
    )
    return replaced.replace("ORDER BY m.PBVID DESC;", extra, 1)


def ap_state_sql(pbv_id: str, pz_id: str) -> str:
    """采购发票凭证与应付审核状态：gl行数|ap_detail带pz行数|审核人非空(1/0)|原始明细行数。"""
    pid = safe_id(pbv_id)
    pz = safe_pz(pz_id)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:'\n"
        f"  + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.GL_accvouch WHERE coutno_id = N'{pz}')) + N'|'\n"
        f"  + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ap_Detail WHERE cPZid = N'{pz}')) + N'|'\n"
        "  + CONVERT(varchar(1), CASE WHEN LTRIM(RTRIM(ISNULL(h.cPBVVerifier, N''))) <> N'' THEN 1 ELSE 0 END) + N'|'\n"
        "  + CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.Ap_Detail AS d\n"
        "      WHERE d.cVouchType = h.cPBVBillType AND d.cVouchID = h.cPBVCode AND d.cProcStyle = d.cVouchType)) AS v\n"
        f"FROM dbo.PurBillVouch AS h WHERE h.PBVID = {pid};\n"
    )


def ap_left_sql(pbv_id: str, pz_id: str) -> str:
    """采购发票取消制单后残留行数（总账、应付明细、发票表体线索号），0 表示清干净。"""
    pid = safe_id(pbv_id)
    pz = safe_pz(pz_id)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(12),\n"
        f"  (SELECT COUNT(*) FROM dbo.GL_accvouch WHERE coutno_id = N'{pz}')\n"
        f"  + (SELECT COUNT(*) FROM dbo.Ap_Detail WHERE cPZid = N'{pz}')\n"
        f"  + (SELECT COUNT(*) FROM dbo.PurBillVouchs WHERE PBVID = {pid} AND cClue IS NOT NULL)) AS v;\n"
    )


def voucher_unaudit_samples() -> list[tuple[str, str]]:
    return [
        ("vu-sale-head", sale_head_sql("100")),
        ("vu-ar-state", ar_state_sql("100", "AR0000000000001")),
        ("vu-ar-left", ar_left_sql("100", "AR0000000000001")),
        ("vu-pick-pu", pick_pu_invoice_sql()),
        ("vu-ap-state", ap_state_sql("100", "AP0000000000001")),
        ("vu-ap-left", ap_left_sql("100", "AP0000000000001")),
    ]
