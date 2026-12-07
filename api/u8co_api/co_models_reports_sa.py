"""销售类报表 /v1/co/reports/open_orders、sales_price_history、customer_churn、dispatch_match、sales_otif
的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（两位小数），数量是数字（六位小数），单价是数字（六位小数）。前三张报表不翻页：
open_orders 和 sales_price_history 用 limit 截断，customer_churn 每张名单各取前 limit 个，counts 是全部个数；
dispatch_match 按发货行翻页（after / next）；sales_otif 的分组和逾期明细各有上限。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import After, Word, _check_span, _real_date

_CUSTOMER = "客户编码，1 到 20 个，每个 1 到 60 个字符"
_INV = "存货编码，1 到 20 个，每个 1 到 60 个字符"

OPEN_ORDERS_SUMMARY = "查询在手订单"
OPEN_ORDERS_DOC = op_doc(
    "按客户、存货或逐订单行汇总未执行完的销售订单余量和余额。basis 选未发货、未出库或未开票口径，缺省 ship。"
)

SALES_PRICE_HISTORY_SUMMARY = "查询销售价格历史"
SALES_PRICE_HISTORY_DOC = op_doc(
    "按销售发票表体逐行列出日期、数量、金额和折算单价，新的在前。customer、inv 至少给一个，只含已复核发票。"
)

CUSTOMER_CHURN_SUMMARY = "分析客户变动"
CUSTOMER_CHURN_DOC = op_doc(
    "按销售发票对比当前窗口和之前的基线窗口，找出新客户、流失客户和收入明显下降的客户。decline_pct 为下降幅度阈值，缺省 30。"
)


def _order(low: str, high: str | None) -> None:
    if high is not None and low > high:
        raise ValueError("date_from 不能晚于 date_to")


class _Dated(CoAuth):
    date_from: str = Field(..., pattern=DATE, description="起始日期 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省为 date")

    @field_validator("date_from", "date_to")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> _Dated:
        _order(self.date_from, self.date_to)
        return self


class OpenOrdersIn(CoAuth):
    basis: Literal["ship", "out", "invoice"] | None = Field(
        None, description="余量口径：ship 未发货（缺省）、out 未出库、invoice 未开票"
    )
    group_by: Literal["customer", "inventory", "order"] | None = Field(
        None, description="汇总方式：customer 按客户（缺省）、inventory 按存货、order 逐订单行"
    )
    customer: list[Word] | None = Field(None, min_length=1, max_length=20, description=_CUSTOMER)
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    person: list[Word] | None = Field(None, min_length=1, max_length=20, description="业务员编码，1 到 20 个")
    date_from: str | None = Field(None, pattern=DATE, description="订单日期起 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="订单日期止 yyyy-MM-dd（含）")
    due_before: str | None = Field(None, pattern=DATE, description="只要预发货日期早于这一天（不含）的行 yyyy-MM-dd")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="返回的最多行数，1 到 1000，缺省 200")

    @field_validator("date_from", "date_to", "due_before")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> OpenOrdersIn:
        if self.date_from is not None:
            _order(self.date_from, self.date_to)
        return self


class SalesPriceHistoryIn(_Dated):
    customer: list[Word] | None = Field(None, min_length=1, max_length=20, description=_CUSTOMER)
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    include_unverified: StrictBool | None = Field(None, description="为 true 时连销售未复核的发票一起列。缺省只含已复核的")
    limit: StrictInt | None = Field(None, ge=1, le=2000, description="返回的最多行数，1 到 2000，缺省 500")

    @model_validator(mode="after")
    def _need_one(self) -> SalesPriceHistoryIn:
        if self.customer is None and self.inv is None:
            raise ValueError("customer 和 inv 至少要给一个")
        return self


class CustomerChurnIn(_Dated):
    lookback_months: StrictInt | None = Field(None, ge=1, le=24, description="基线窗口月数（date_from 之前），1 到 24，缺省 6")
    decline_pct: StrictInt | None = Field(None, ge=1, le=99, description="下降幅度阈值（百分数），1 到 99，缺省 30")
    limit: StrictInt | None = Field(None, ge=1, le=200, description="每张名单最多行数，1 到 200，缺省 50")


class _Page(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")


class OpenOrdersOut(_Page):
    basis: Scalar = Field(None, description="实际使用的余量口径")
    group_by: Scalar = Field(None, description="实际使用的汇总方式")
    as_of: Scalar = Field(None, description="判断逾期的日期（登录日期）")
    count: Scalar = Field(None, description="返回的行数")
    truncated: Scalar = Field(None, description="是否因 limit 而没有返回全部行")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分组键（客户、存货或逐单的订单号等）加 lines、open_qty、open_amount、overdue_lines、earliest_due。"
        "金额本币两位小数，数量六位小数",
    )
    totals: dict[str, Any] | None = Field(None, description="全部符合条件的行的合计：lines、open_amount、customers")


class SalesPriceHistoryOut(_Page):
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期")
    count: Scalar = Field(None, description="返回的行数")
    truncated: Scalar = Field(None, description="是否因 limit 而没有返回全部行")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="新的在前：发票日期、号、客户、存货、qty、amount、amount_tax、unit_price、unit_price_tax、currency。"
        "金额本币两位小数，单价六位小数",
    )


_CHURN_ROW = "每行客户、person_name、first_date、last_date、revenue_current、revenue_baseline、months_current、months_baseline"


class CustomerChurnOut(_Page):
    lookback_months: Scalar = Field(None, description="实际使用的基线月数")
    decline_pct: Scalar = Field(None, description="实际使用的下降阈值")
    new: list[dict[str, Any]] | None = Field(None, description="新客户。" + _CHURN_ROW)
    lost: list[dict[str, Any]] | None = Field(None, description="流失客户。" + _CHURN_ROW)
    declining: list[dict[str, Any]] | None = Field(None, description="收入下降的客户。" + _CHURN_ROW)
    counts: dict[str, Any] | None = Field(None, description="各名单的全部个数：new、lost、declining，和当前窗口有发票的客户数 active")
    windows: dict[str, Any] | None = Field(
        None, description="实际使用的窗口：current_from、current_to、baseline_from、baseline_to"
    )


class DispatchMatchIn(CoAuth):
    date_from: str = Field(..., pattern=DATE, description="发货日期起 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="发货日期止 yyyy-MM-dd（含），缺省为 date；区间最多 366 天")
    partner: Word | None = Field(None, description="客户编码")
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    include_unverified: StrictBool | None = Field(None, description="为 true 时含未审核的发退货单。缺省只含已审核")
    include_closed: StrictBool | None = Field(None, description="为 false 时去掉已关闭的发退货单。缺省 true")
    open_only: StrictBool | None = Field(None, description="为 true 时只要未开票数量或未回款金额不为 0 的行")
    invoice_date_from: str | None = Field(
        None, pattern=DATE, description="只要在此日期（含）以后开过发票的发货行 yyyy-MM-dd"
    )
    invoice_date_to: str | None = Field(
        None, pattern=DATE, description="只要在此日期（含）以前开过发票的发货行 yyyy-MM-dd"
    )
    after: After | None = Field(None, description="上一页响应的 next，原样传回；翻页时其他条件保持不变")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页行数，1 到 1000，缺省 200")

    @field_validator("date_from", "date_to", "invoice_date_from", "invoice_date_to")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> DispatchMatchIn:
        _check_span(self.date_from, self.date_to)
        low, high = self.invoice_date_from, self.invoice_date_to
        if low is not None and high is not None and low > high:
            raise ValueError("invoice_date_from 不能晚于 invoice_date_to")
        return self


class DispatchMatchOut(_Page):
    date_from: Scalar = Field(None, description="发货日期起")
    date_to: Scalar = Field(None, description="发货日期止")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每个发退货单行一行：单据、客户、存货信息，shipped_*、invoiced_*、received_*（带 nat 的为本币）、"
        "open_invoice_qty、open_receipt",
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="整个过滤范围的合计（不受翻页影响）：count、shipped_qty、shipped_nat_amount、invoiced_qty 等",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")


DISPATCH_MATCH_SUMMARY = "勾对发货开票收款"
DISPATCH_MATCH_DOC = op_doc(
    "按发退货单行列出发货、开票、回款的数量和金额，以及未开票数量和未回款金额。date_from 必填，区间最多 366 天，按 next 翻页。"
)

SALES_OTIF_SUMMARY = "统计订单准时交付"
SALES_OTIF_DOC = op_doc(
    "按预发货日期统计已审核销售订单行的准时、延迟、足量准时和逾期未发，并列出逾期未发货的订单行。date_from 必填，basis 选发货口径。"
)


class SalesOtifIn(CoAuth):
    date_from: str = Field(..., pattern=DATE, description="预发货日期起 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="预发货日期止 yyyy-MM-dd（含），缺省不设上限")
    customer: list[Word] | None = Field(None, min_length=1, max_length=20, description=_CUSTOMER)
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    group_by: Literal["customer", "material", "none"] | None = Field(
        None, description="分组：customer 客户（缺省）、material 物料、none 不分组（只有合计）"
    )
    basis: Literal["ship", "out"] | None = Field(
        None, description="发货口径：ship 已审核发货单（缺省）、out 已审核销售出库单"
    )
    overdue_limit: StrictInt | None = Field(None, ge=1, le=200, description="逾期明细最多行数，1 到 200，缺省 50")

    @field_validator("date_from", "date_to")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> SalesOtifIn:
        _order(self.date_from, self.date_to)
        return self


_OTIF_COUNTS = "lines、shipped_lines、on_time、late、in_full_on_time、open_overdue、not_due"


class SalesOtifOut(_Page):
    as_of: Scalar = Field(None, description="判断逾期的日期（登录日期）")
    date_from: Scalar = Field(None, description="预发货日期起")
    date_to: Scalar = Field(None, description="预发货日期止；请求没给时为 null")
    basis: Scalar = Field(None, description="实际使用的发货口径")
    group_by: Scalar = Field(None, description="实际使用的分组")
    truncated: Scalar = Field(None, description="分组是否超过 1000 组而没有全部返回")
    groups: list[dict[str, Any]] | None = Field(
        None,
        description="按订单行数从多到少：分组键加 " + _OTIF_COUNTS + "。group_by=none 时为空数组",
    )
    totals: dict[str, Any] | None = Field(None, description="全部订单行的计数：" + _OTIF_COUNTS + "，另有 no_due_date")
    overdue: list[dict[str, Any]] | None = Field(
        None,
        description="逾期未发货的订单行，预发货日期从早到晚：订单号、客户、存货、qty、shipped_qty、due_date、days_overdue",
    )
    overdue_total: Scalar = Field(None, description="逾期未发货的订单行总数（可能大于 overdue 的行数）")
