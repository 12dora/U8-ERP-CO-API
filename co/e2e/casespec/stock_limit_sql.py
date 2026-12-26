"""限额领料单自身用例（stock_limit）的回读 SQL。单据 id 只接受正整数（safe_id），再拼进 SQL。"""

from __future__ import annotations

from co.e2e.casespec.mfg_sources_sql import _qty, _text
from co.e2e.casespec.stock_misc_sql import safe_id


def plan_sql(doc: str) -> str:
    """每行 行 id|仓库|存货|计划数量|本次数量|备注。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) + N'|' + {_text('b.cWhCode')} + N'|' + {_text('b.cInvCode')} + N'|'
  + {_qty('b.iPlanQuantity')} + N'|' + {_qty('b.iActiQuantity')} + N'|' + {_text("ISNULL(b.cbMemo, N'')")} AS v
FROM dbo.MatchVouchs AS b WHERE b.ID = {safe_id(doc)} ORDER BY b.AutoID;
"""


def out_count_sql(out: str) -> str:
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v FROM dbo.rdrecord11 WHERE ID = {safe_id(out)};\n"


def stock_limit_samples() -> list[tuple[str, str]]:
    return [("li_plan", plan_sql("1")), ("li_out_count", out_count_sql("1"))]
