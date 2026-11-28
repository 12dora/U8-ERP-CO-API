"""现金流量明细表 /v1/co/reports/cash_flow_detail 和现金流量凭证查询 cash_flow_vouchers 的请求和响应。
字段名与桥一致，响应放行桥多给的字段。

筛选条件与 cash_flow 相同，另有项目条件和翻页。金额是数字（本币，两位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, Field, StrictInt

from u8co_api.co_doctext import PAGE, op_doc
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_reports import After, Word
from u8co_api.co_models_reports_fin import CashFlowIn

_DB = "只查数据库，不调用 U8 组件"
_NEXT = "下一页的 after。最后一页为 null"
_MONEY = "金额为数字（本币，两位小数）"
_FILTERS = (
    "期间、记账范围同 cash_flow：fiscal_year 缺省为登录日期（date）的年份，period_from 缺省 1，"
    "period_to 缺省取登录月份（会计年度不是登录年度时取 12），include_unposted 为 true 时连未记账凭证一起查"
)
_SIGN = "流入类项目金额 = 贷方 − 借方，流出类项目金额 = 借方 − 贷方（项目不在档案里时按贷方 − 借方）"
_PERM = "总账选项「明细账查询权限控制到科目」打开时，只返回操作员有查询权限的科目分录"

CASH_FLOW_DETAIL_SUMMARY = "现金流量明细表"
CASH_FLOW_DETAIL_DOC = op_doc(
    "逐条列出凭证分录上指定的现金流量项目。",
    (
        "用法",
        (
            _FILTERS,
            "item 只查一个现金流量项目",
            "按期间、制单日期、凭证类别、凭证号、分录号、项目排序；" + PAGE,
        ),
    ),
    (
        "规则",
        (
            "一行是一条分录上的一个现金流量项目；作废凭证不列",
            _SIGN,
            "同样的筛选条件下，按项目和期间汇总 amount，结果与 cash_flow 的 periods 一致（受科目权限限制时只含可查询的分录）",
            _PERM,
            _DB,
        ),
    ),
)

CASH_FLOW_VOUCHERS_SUMMARY = "现金流量凭证查询"
CASH_FLOW_VOUCHERS_DOC = op_doc(
    "列出指定了现金流量项目的凭证，每张凭证附各项目金额。",
    (
        "用法",
        (
            _FILTERS,
            "item 只查含该现金流量项目的凭证，cash_items 也只列该项目",
            "按期间、凭证类别、凭证号排序；limit 是每页凭证张数；" + PAGE,
        ),
    ),
    (
        "规则",
        (
            "digest 是凭证第一条分录的摘要；作废凭证不列",
            "cash_items 按项目汇总本张凭证的金额。" + _SIGN,
            _PERM + "；digest 取可查询的第一条分录",
            _DB,
        ),
    ),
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
        description="分录行：period、date（制单日期）、sign（凭证类别字）、no（凭证号）、entry（分录号）、account（科目编码）、"
        "digest、item、item_name、class_code（一级分类编码）、direction（in 或 out，项目不在档案里时为 null）、"
        "debit、credit、amount、posted。" + _MONEY,
    )


class CashFlowVouchersOut(_CashLineOut):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="凭证：period、sign、no、date、posted、digest、cash_items（item、item_name、direction、amount）。"
        + _MONEY,
    )
