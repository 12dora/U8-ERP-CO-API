"""出纳账 /v1/co/reports/bank_diary、cash_diary、funds_daily 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（两位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import PAGE, op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import _AFTER, _MONEY, _NEXT, After, CodePrefix, _real_date
from u8co_api.co_models_reports_detail import _LIMIT, _gl_dates, _gl_periods

BANK_DIARY_SUMMARY = "银行日记账"
CASH_DIARY_SUMMARY = "现金日记账"
FUNDS_DAILY_SUMMARY = "资金日报"

_DATA_AUTH = "数据权限同科目明细账（gl_detail）：科目（总账选项控制到科目时）和分录上的辅助项"


def _diary_doc(title: str, kind: str, auth: str) -> str:
    return op_doc(
        f"查{title}：{kind}科目的分录、期初、区间借贷合计、期末和逐行余额。",
        (
            "用法",
            (
                f"code 是带{kind}属性的科目；include_sub 缺省 true，含它下面带{kind}属性的末级科目，false 时 code 须是末级科目",
                "period_from / period_to 与 date_from / date_to 二选一，日期须在同一年度",
                PAGE,
            ),
        ),
        (
            "规则",
            (
                "不含作废凭证；缺省只含已记账凭证，include_unposted 为 true 时含未记账凭证（起始期间之前的计入期初）",
                "cashier_signed_only 为 true 时只列出纳已签字的分录，合计和余额按列出的分录累计，期初不受影响",
                "期间大于 12 的记录缺省不列；include_adjust 为 true 时一并列出并计入合计和余额，期末余额会与总账余额不同",
                "items 按科目、期间、日期、凭证类别、凭证号、分录号排序，balance 按科目分别滚动；"
                "顶层的期初、合计、期末是全部科目之和，accounts 按科目列出",
                "科目未设币种时 currency、debit_fc、credit_fc、rate 为 null",
                "只返回分录，不返回日小计、月计、累计行",
                f"功能权限：{title}查询（{auth}）；{_DATA_AUTH}",
                "控制到科目时，对 code 没有科目权限、且（include_sub 为 true 时）对其下级的末级科目也都没有权限，返回 403",
                "只查数据库，不调用 U8 组件",
            ),
        ),
    )


BANK_DIARY_DOC = _diary_doc("银行日记账", "银行", "GL040301")
CASH_DIARY_DOC = _diary_doc("现金日记账", "现金", "GL040101")

FUNDS_DAILY_DOC = op_doc(
    "查资金日报：一个日期各现金、银行科目的昨日余额、当日借方、当日贷方、余额和借贷笔数。",
    (
        "用法",
        (
            "date 是报表日期（必填），同时作为登录日期",
            "kind 取 bank（银行科目）、cash（现金科目）或 both（缺省）；grade_from / grade_to 限定输出的科目级次（缺省 1 到 9）",
            "activity 取 moved（缺省，只列当日有发生的科目）、nonzero（本币或外币有余额，或当日有发生）、all（全部）",
            "当日有发生指本币、外币发生额或笔数任一不为 0",
        ),
    ),
    (
        "规则",
        (
            "金额借方为正、贷方为负：opening 是报表日期之前的余额，closing = opening + debit − credit",
            "不含作废凭证；缺省只含已记账凭证，include_unposted 为 true 时含未记账凭证",
            "标错凭证的分录计入金额、不计笔数（与 U8 资金日报一致）",
            "上级科目由末级科目汇总；totals 只合计末级科目，不受级次和 activity 影响",
            "设了币种的科目另有 opening_fc、debit_fc、credit_fc、closing_fc，其他科目为 null",
            f"功能权限：资金日报查询（GL040501）；{_DATA_AUTH}",
            "只查数据库，不调用 U8 组件",
        ),
    ),
    ("限制", ("不分页，超过 2000 行返回 400，请缩小级次范围",)),
)


class _DiaryIn(CoAuth):
    code: CodePrefix = Field(..., description="科目编码，1 到 40 位数字、字母、点或短横")
    include_sub: StrictBool | None = Field(None, description="缺省 true：含下级的末级科目；false 只查 code 本身（须是末级科目）")
    fiscal_year: StrictInt | None = Field(
        None,
        ge=2000,
        le=2099,
        description="会计年度。按期间查询时缺省为登录日期（date）的年份；按日期查询时取日期的年份，给了就必须一致",
    )
    period_from: StrictInt | None = Field(None, ge=1, le=12, description="起始期间，1 到 12。与日期二选一")
    period_to: StrictInt | None = Field(None, ge=1, le=12, description="截止期间，1 到 12，不小于 period_from")
    date_from: str | None = Field(None, pattern=DATE, description="起始日期 yyyy-MM-dd（含）。与期间二选一")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），与 date_from 同一年")
    include_unposted: StrictBool | None = Field(None, description="缺省 false；true 时含未记账凭证")
    cashier_signed_only: StrictBool | None = Field(None, description="缺省 false；true 时只列出纳已签字的分录")
    include_adjust: StrictBool | None = Field(None, description="缺省 false；true 时含期间大于 12 的记录")
    after: After | None = Field(None, description=_AFTER)
    limit: StrictInt | None = Field(None, ge=1, le=1000, description=_LIMIT)

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> _DiaryIn:
        periods = self.period_from is not None or self.period_to is not None
        dates = self.date_from is not None or self.date_to is not None
        if periods == dates:
            raise ValueError("period_from / period_to 与 date_from / date_to 必须二选一")
        if periods:
            _gl_periods(self.period_from, self.period_to)
        else:
            _gl_dates(self.date_from, self.date_to, self.fiscal_year)
        return self

    def audit_ref(self) -> str:
        return self.code


class BankDiaryIn(_DiaryIn):
    pass


class CashDiaryIn(_DiaryIn):
    pass


class FundsDailyIn(CoAuth):
    date: str = Field(..., pattern=DATE, description="报表日期 yyyy-MM-dd，必填；同时作为登录日期")
    include_unposted: StrictBool | None = Field(None, description="缺省 false；true 时含未记账凭证")
    kind: Literal["bank", "cash", "both"] | None = Field(
        None, description="bank 银行科目，cash 现金科目，both 两类（缺省）"
    )
    grade_from: StrictInt | None = Field(None, ge=1, le=9, description="输出的最小科目级次，缺省 1")
    grade_to: StrictInt | None = Field(None, ge=1, le=9, description="输出的最大科目级次，缺省 9")
    activity: Literal["all", "moved", "nonzero"] | None = Field(
        None, description="moved 当日有发生（缺省），nonzero 本币或外币有余额或当日有发生，all 全部"
    )

    @field_validator("date")
    @classmethod
    def _day(cls, value: str) -> str:
        return _real_date(value)

    @model_validator(mode="after")
    def _grades(self) -> FundsDailyIn:
        low = 1 if self.grade_from is None else self.grade_from
        high = 9 if self.grade_to is None else self.grade_to
        if low > high:
            raise ValueError("grade_from 不能大于 grade_to")
        return self

    def audit_ref(self) -> str:
        return self.date


class _DiaryOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    fiscal_year: Scalar = Field(None, description="会计年度")
    code: Scalar = Field(None, description="科目编码")
    name: Scalar = Field(None, description="科目名称")
    leaf: Scalar = Field(None, description="是否末级科目")
    include_sub: Scalar = Field(None, description="是否含下级科目")
    include_unposted: Scalar = Field(None, description="是否含未记账凭证")
    cashier_signed_only: Scalar = Field(None, description="是否只列出纳已签字的分录")
    include_adjust: Scalar = Field(None, description="是否含期间大于 12 的记录")
    period_from: Scalar = Field(None, description="起始期间（按日期查询时是 date_from 的月份）")
    period_to: Scalar = Field(None, description="截止期间")
    date_from: Scalar = Field(None, description="起始日期，按期间查询时为 null")
    date_to: Scalar = Field(None, description="截止日期，按期间查询时为 null")
    open_dir: Scalar = Field(None, description="期初方向：借、贷、平。期初、合计、期末是整个区间的，每页相同")
    open_debit: Scalar = Field(None, description="期初借方余额")
    open_credit: Scalar = Field(None, description="期初贷方余额")
    total_debit: Scalar = Field(None, description="区间借方合计")
    total_credit: Scalar = Field(None, description="区间贷方合计")
    close_dir: Scalar = Field(None, description="期末方向")
    close_debit: Scalar = Field(None, description="期末借方余额")
    close_credit: Scalar = Field(None, description="期末贷方余额")
    line_count: Scalar = Field(None, description="区间分录行数")
    accounts: list[dict[str, Any]] | None = Field(
        None,
        description="按科目编码列出本次查询的末级科目：code、name、currency、open_dir、open_debit、open_credit、"
        "total_debit、total_credit、close_dir、close_debit、close_credit、line_count。每页都给全部科目。" + _MONEY,
    )
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分录：period、date、sign（凭证类别）、no、entry、account、account_name、digest、debit、credit、"
        "dir 和 balance（本科目的滚动余额方向、绝对值）、posted、settle、settle_name（结算方式）、ticket_no、"
        "ticket_date（票据号、票据日期）、contra（对方科目）、cashier（出纳签字人）、currency、debit_fc、credit_fc、"
        "rate。" + _MONEY,
    )
    next: Scalar = Field(None, description=_NEXT)


class BankDiaryOut(_DiaryOut):
    pass


class CashDiaryOut(_DiaryOut):
    pass


class FundsDailyOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    date: Scalar = Field(None, description="报表日期")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="会计期间（报表日期的月份）")
    include_unposted: Scalar = Field(None, description="是否含未记账凭证")
    kind: Scalar = Field(None, description="bank、cash 或 both")
    grade_from: Scalar = Field(None, description="最小科目级次")
    grade_to: Scalar = Field(None, description="最大科目级次")
    activity: Scalar = Field(None, description="all、moved 或 nonzero")
    count: Scalar = Field(None, description="items 行数")
    totals: dict[str, Any] | None = Field(
        None, description="全部末级资金科目合计：opening、debit、credit、closing、debit_count、credit_count。" + _MONEY
    )
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按科目编码排序：code、name、grade、leaf、bank、cash、currency、opening、debit、credit、closing、"
        "debit_count、credit_count、opening_fc、debit_fc、credit_fc、closing_fc。借方为正、贷方为负。" + _MONEY,
    )
