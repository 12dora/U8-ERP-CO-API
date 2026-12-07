"""现金流量明细表 /v1/co/reports/cash_flow_detail 和现金流量凭证查询 cash_flow_vouchers 的请求和响应。
字段名与桥一致，响应放行桥多给的字段。

筛选条件与 cash_flow 相同，另有项目条件和翻页。金额是数字（本币，两位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, Field, StrictInt

from u8co_api.co_doctext import op_doc
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_reports import After, Word
from u8co_api.co_models_reports_fin import CashFlowIn

_NEXT = "下一页的 after。最后一页为 null"
_MONEY = "金额为数字（本币，两位小数）"

CASH_FLOW_DETAIL_SUMMARY = "现金流量明细表"
CASH_FLOW_DETAIL_DOC = op_doc(
    "逐条列出凭证分录上指定的现金流量项目，作废凭证不列。筛选条件同 cash_flow，另可按 item 过滤，按 next 翻页。"
)

CASH_FLOW_VOUCHERS_SUMMARY = "现金流量凭证查询"
CASH_FLOW_VOUCHERS_DOC = op_doc(
    "列出指定了现金流量项目的凭证，每张凭证附各项目金额，作废凭证不列。筛选条件同 cash_flow，另可按 item 过滤，按 next 翻页。"
)


class _CashLineIn(CashFlowIn):
    item: Word | None = Field(None, description="现金流量项目编码，1 到 60 个字符")
    after: After | None = Field(None, description="上一页响应的 next，原样传回；翻页时其他条件保持不变")


class CashFlowDetailIn(_CashLineIn):
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页行数，1 到 1000，缺省 200")


class CashFlowVouchersIn(_CashLineIn):
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页凭证张数，1 到 1000，缺省 200")


class _CashLineOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period_from: Scalar = Field(None, description="起始期间")
    period_to: Scalar = Field(None, description="截止期间")
    include_unposted: Scalar = Field(None, description="是否含未记账凭证")
    item: Scalar = Field(None, description="项目条件，没给时为 null")
    next: Scalar = Field(None, description=_NEXT)


class CashFlowDetailOut(_CashLineOut):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分录行：period、date、sign、no、entry、account、digest、item、direction（in 或 out）、debit、credit、"
        "amount、posted。" + _MONEY,
    )


class CashFlowVouchersOut(_CashLineOut):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="凭证：period、sign、no、date、posted、digest、cash_items（item、item_name、direction、amount）。"
        + _MONEY,
    )
