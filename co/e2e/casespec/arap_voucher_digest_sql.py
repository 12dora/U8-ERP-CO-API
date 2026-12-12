"""销售发票按行摘要用例（arap_voucher_digest）的回读 SQL。

只读；标识符是常量。外部业务号只接受 AR 加数字（safe_pz）再拼进 SQL。每条 SQL 每行输出 ROW:<值>。
"""

from __future__ import annotations

from co.e2e.casespec.arap_voucher_merge_sql import safe_pz


def line_digest_sql(pz: str) -> str:
    """凭证每一行（按 inid）：inid|cdigest。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(varchar(6), g.inid) + N'|' + ISNULL(g.cdigest, N'') AS v\n"
        f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe_pz(pz)}' ORDER BY g.inid;\n"
    )


def voucher_digest_samples() -> list[tuple[str, str]]:
    return [("avd-line-digest", line_digest_sql("AR0000000000001"))]
