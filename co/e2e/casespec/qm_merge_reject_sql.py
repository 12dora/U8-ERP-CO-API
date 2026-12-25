"""合并检验的不良品处理单、来料合并检验用例（qm_merge_reject）的回读 SQL。"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id


def arrival_line_sql(arrival: str) -> str:
    """一行：<到货行 Autoid>|<存货编码>。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + CONVERT(varchar(20), s.Autoid) + N'|' + LTRIM(RTRIM(s.cInvCode)) AS v\n"
        f"FROM dbo.PU_ArrivalVouchs AS s WHERE s.ID = {safe_id(arrival)} ORDER BY s.Autoid;\n"
    )


def check_inv_sql(check: str) -> str:
    """一行：<检验单存货编码>。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + LTRIM(RTRIM(q.CINVCODE)) AS v FROM dbo.QMCHECKVOUCHER AS q WHERE q.ID = {safe_id(check)};\n"


def detail_flags_sql(check: str) -> str:
    """一行：按 AUTOID 顺序的合并明细不良品处理标记，如 10。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + (SELECT CONVERT(varchar(1), ISNULL(CONVERT(int, m.BREJFLAG), 0))"
        f" FROM dbo.QMMergeCheckDetail AS m WHERE m.ID = {safe_id(check)} ORDER BY m.AUTOID FOR XML PATH('')) AS v;\n"
    )


def reject_link_sql(reject: str) -> str:
    """一行：<合并标记>|<合并明细 AUTOID>|<待处理数量>|<表体行数>|<来源行与合并明细一致 1/0>。"""
    ref = safe_id(reject)
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(5), ISNULL(CONVERT(int, r.BMERGECHECKFLAG), 0))
  + N'|' + CONVERT(varchar(20), ISNULL(r.MERGECHECKAUTOID, 0))
  + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(r.FSUMQUANTITY, 0)))
  + N'|' + CONVERT(varchar(10), (SELECT COUNT(*) FROM dbo.QMREJECTVOUCHERS AS s WHERE s.ID = r.ID))
  + N'|' + CASE WHEN EXISTS (SELECT 1 FROM dbo.QMMergeCheckDetail AS m WHERE m.AUTOID = r.MERGECHECKAUTOID
      AND m.ID = r.CHECKID AND m.SOURCEAUTOID = r.SOURCEAUTOID) THEN N'1' ELSE N'0' END AS v
FROM dbo.QMREJECTVOUCHER AS r WHERE r.ID = {ref};
"""


def qm_merge_reject_samples() -> list[tuple[str, str]]:
    return [
        ("qm-mrej-arrival-line", arrival_line_sql("100")),
        ("qm-mrej-inv", check_inv_sql("100")),
        ("qm-mrej-flags", detail_flags_sql("100")),
        ("qm-mrej-link", reject_link_sql("100")),
    ]
