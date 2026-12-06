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

_DB = "只查数据库，不调用 U8 组件"
_CUSTOMER = "客户编码，1 到 20 个，每个 1 到 60 个字符"
_INV = "存货编码，1 到 20 个，每个 1 到 60 个字符"

OPEN_ORDERS_SUMMARY = "在手订单"
OPEN_ORDERS_DOC = op_doc(
    "未执行完的销售订单行，按客户、存货或逐单汇总未发货（或未出库、未开票）的数量和金额。",
    (
        "用法",
        (
            "basis 选余量口径：ship 未发货（缺省）、out 未出库、invoice 未开票",
            "group_by 选汇总方式：customer 按客户（缺省）、inventory 按存货、order 逐订单行",
            "date_from、date_to 限订单日期；due_before 只要预发货日期早于这一天的行；都不给就是全部在手订单",
            "超过 limit 的行不返回，truncated 为 true；totals 覆盖全部符合条件的行，不受 limit 影响",
        ),
    ),
    (
        "规则",
        (
            "在手订单行：订单表头和表行都没有关闭人，且所选口径的余量（订单数量 − 累计发货、出库或开票数量）大于 0；"
            "订单是否审核不限，同订单执行（order_execution）",
            "open_amount = 余量 × 本币价税合计 ÷ 订单数量（元）",
            "overdue_lines 是预发货日期早于登录日期（date）的行数，as_of 就是该日期",
            "按客户、存货汇总按余额金额从大到小；逐订单行按预发货日期从早到晚",
            "open_qty 是存货主计量单位的数量；按客户汇总时混有不同计量单位，数量只作参考",
            _DB,
        ),
    ),
)

SALES_PRICE_HISTORY_SUMMARY = "销售价格历史"
SALES_PRICE_HISTORY_DOC = op_doc(
    "销售发票表体逐行列出日期、数量、金额和折算的单价，新的在前，用来看某客户或某存货的价格走势。",
    (
        "用法",
        (
            "customer、inv 至少要给一个；date_to 缺省为登录日期（date）",
            "超过 limit 的行不返回（最旧的被截掉），truncated 为 true",
            "include_unverified 为 true 时连销售未复核的发票一起列，缺省只含已复核的",
        ),
    ),
    (
        "规则",
        (
            "不含期初发票；红字发票的数量、金额是负数，照实列出",
            "amount 无税、amount_tax 价税合计，均为本币（元）；currency 是发票币种（外币发票的金额也已折成本币）",
            "unit_price = amount ÷ qty，unit_price_tax = amount_tax ÷ qty，六位小数；qty 为 0 时为 null",
            "qty 是存货主计量单位的数量",
            _DB,
        ),
    ),
)

CUSTOMER_CHURN_SUMMARY = "客户变动"
CUSTOMER_CHURN_DOC = op_doc(
    "按销售发票对比当前窗口和之前的基线窗口，找出新客户、流失客户和收入明显下降的客户。",
    (
        "用法",
        (
            "当前窗口是 date_from 到 date_to（缺省为登录日期）；基线窗口是 date_from 之前的 lookback_months 个月，缺省 6 个月",
            "decline_pct 是下降幅度阈值，缺省 30：当前月均收入低于基线月均收入的 (100 − decline_pct)% 才算下降",
            "new、lost、declining 三张名单各取前 limit 个；counts 是各名单的全部个数，active 是当前窗口有发票的客户数",
        ),
    ),
    (
        "规则",
        (
            "收入 = 已复核、非期初的销售发票的无税本币金额，红字发票是负数，照实相加",
            "new：当前窗口有发票且 revenue_current 大于 0，date_from 之前从没有过发票（first_date 不早于 date_from）",
            "lost：基线窗口收入为正，当前窗口没有任何发票",
            "declining：两个窗口都有发票，基线收入为正，且当前月均收入低于阈值",
            "月均 = 窗口收入 ÷ 窗口月数；窗口恰好是整月（月初到月末）时月数是整数，否则按天数 ÷ 30.4375 折算",
            "months_current、months_baseline 是窗口里有发票的自然月个数；first_date、last_date 是到 date_to 为止的第一张、最后一张发票日期",
            "person_name 是该客户最后一张发票上的业务员",
            "新客户按当前收入、流失客户按基线收入、下降客户按月均收入下降额，从大到小",
            _DB,
        ),
    ),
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
        description="分组键（customer_code、customer_name；inv_code、inv_name、unit；逐单时 so_code、so_date、customer_name、"
        "inv_code、inv_name、unit、due_date）、lines、open_qty、open_amount、overdue_lines、earliest_due。"
        "金额为数字（本币，两位小数），数量为数字（六位小数）",
    )
    totals: dict[str, Any] | None = Field(None, description="全部符合条件的行的合计：lines、open_amount、customers")


class SalesPriceHistoryOut(_Page):
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期")
    count: Scalar = Field(None, description="返回的行数")
    truncated: Scalar = Field(None, description="是否因 limit 而没有返回全部行")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="新的在前：date、code、customer_code、customer_name、inv_code、inv_name、unit、qty、amount、amount_tax、"
        "unit_price、unit_price_tax、currency。金额为数字（本币，两位小数），单价为数字（六位小数）",
    )


_CHURN_ROW = (
    "按收入从大到小：customer_code、customer_name、person_name、first_date、last_date、revenue_current、"
    "revenue_baseline、months_current、months_baseline"
)


class CustomerChurnOut(_Page):
    lookback_months: Scalar = Field(None, description="实际使用的基线月数")
    decline_pct: Scalar = Field(None, description="实际使用的下降阈值")
    new: list[dict[str, Any]] | None = Field(None, description="新客户。" + _CHURN_ROW)
    lost: list[dict[str, Any]] | None = Field(None, description="流失客户。" + _CHURN_ROW)
    declining: list[dict[str, Any]] | None = Field(None, description="收入下降的客户（按月均下降额排序）。" + _CHURN_ROW)
    counts: dict[str, Any] | None = Field(None, description="各名单的全部个数：new、lost、declining，和当前窗口有发票的客户数 active")
    windows: dict[str, Any] | None = Field(None, description="实际使用的窗口：current_from、current_to、baseline_from、baseline_to")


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
        description="每个发退货单行一行，按发货日期、单据、行排序：id、line_id、row_no、code、date、return（退货）、verified、"
        "closed、partner、partner_name、dept_code、person_code、sale_type、currency、wh_code、inv_code、inv_name、inv_std；"
        "shipped_qty、shipped_amount（原币价税合计）、shipped_net_amount（原币无税）、shipped_nat_amount（本币价税合计）、"
        "shipped_nat_net_amount（本币无税）；invoiced_qty、invoiced_amount、invoiced_nat_amount（价税合计）；"
        "received_amount、received_nat_amount（回款）；open_invoice_qty（未开票数量）、open_receipt（未回款金额原币）",
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="整个过滤范围的合计（不受翻页影响）：count（行数）、shipped_qty、shipped_nat_amount、invoiced_qty、"
        "invoiced_nat_amount、received_nat_amount",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")


DISPATCH_MATCH_SUMMARY = "发货单开票收款勾对"
DISPATCH_MATCH_DOC = op_doc(
    "按发退货单行列出发货、开票、回款的数量和金额，以及未开票数量和未回款金额。",
    (
        "用法",
        (
            "date_from 必填，按发货日期取区间；date_to 缺省为 date；区间最多 366 天",
            "可按客户 partner、存货 inv 过滤；include_unverified、include_closed、open_only 控制单据范围",
            "invoice_date_from、invoice_date_to 只用来挑选发货行，行上的开票和回款仍是该行全部发票的合计",
            "按 next 翻页；totals 覆盖整个过滤范围",
        ),
    ),
    (
        "规则",
        (
            "口径同 U8「发货单开票收款勾对表」：开票数量、开票金额、回款金额按该发货行的销售发票行合计，不含作废发票",
            "open_invoice_qty = 发货数量 − 开票数量；开票结清和超开的行为 0；退货行为负数",
            "open_receipt = 未开票金额 + 已开票金额 − 已回款金额（原币）",
            "amount 结尾的字段中，不带 nat 的是原币（currency），带 nat 的是本币",
            _DB,
        ),
    ),
    ("权限", ("数据权限同发货单查询：客户、部门、业务员、销售类型、存货、仓库，逐行过滤",)),
)

SALES_OTIF_SUMMARY = "销售订单准时交付"
SALES_OTIF_DOC = op_doc(
    "已审核销售订单行按预发货日期统计准时、延迟、足量准时和逾期未发，并列出逾期未发货的订单行。",
    (
        "用法",
        (
            "date_from、date_to 是预发货日期（订单行）的窗口，date_to 缺省不设上限",
            "basis 选发货口径：ship 已审核发货单（缺省）、out 已审核销售出库单",
            "group_by 取 customer（缺省）、material 或 none；none 时 groups 为空，只有 totals",
            "按登录日期（date）判断逾期，响应的 as_of 就是它",
        ),
    ),
    (
        "规则",
        (
            "首次发货取挂在订单行上的已审核、数量大于 0 的发货单行（不含退货单）或销售出库单行里最早的日期，"
            "只比日期：不晚于预发货日期为 on_time，晚于为 late",
            "in_full_on_time：预发货日期（含）之前上述单据的累计数量不少于订单行数量（主计量单位）",
            "每个订单行恰好落在三类之一：shipped_lines（有首次发货，部分发货也算）、"
            "open_overdue（没有首次发货，预发货日期早于 as_of）、not_due（没有首次发货，预发货日期不早于 as_of）；"
            "lines = shipped_lines + open_overdue + not_due",
            "预发货日期为空的行不进统计，订单日期在窗口内的计入 totals.no_due_date",
            "已关闭且从未发货的订单行视为作废，不进统计；overdue 明细的 shipped_qty 是订单行上的累计数量，含未审核单据",
            "groups 按订单行数从多到少，最多 1000 组，超出时 truncated 为 true",
            "overdue 按预发货日期从早到晚，最多 overdue_limit 行；overdue_total 是逾期未发货行的总数",
            _DB,
        ),
    ),
    ("权限", ("数据权限同销售订单查询：客户、部门、业务员、销售类型、存货，逐行过滤",)),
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
        description="按订单行数从多到少：分组键（customer_code、customer_name；inv_code、inv_name、unit）、"
        + _OTIF_COUNTS
        + "。group_by=none 时为空数组",
    )
    totals: dict[str, Any] | None = Field(None, description="全部订单行的计数：" + _OTIF_COUNTS + "，另有 no_due_date")
    overdue: list[dict[str, Any]] | None = Field(
        None,
        description="逾期未发货的订单行，预发货日期从早到晚：so_code、so_date、customer_name、inv_code、inv_name、unit、"
        "qty、shipped_qty、due_date、days_overdue。数量为数字（六位小数）",
    )
    overdue_total: Scalar = Field(None, description="逾期未发货的订单行总数（可能大于 overdue 的行数）")
