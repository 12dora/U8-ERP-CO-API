"""出纳账 /v1/co/reports/bank_diary、cash_diary、funds_daily 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（两位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import _AFTER, _MONEY, _NEXT, After, CodePrefix, _real_date
from u8co_api.co_models_reports_detail import _LIMIT, _gl_dates, _gl_periods

BANK_DIARY_SUMMARY = "银行日记账"
CASH_DIARY_SUMMARY = "现金日记账"
FUNDS_DAILY_SUMMARY = "资金日报"


def _diary_doc(title: str, kind: str, auth: str) -> str:
    return op_doc(
        f"查{title}：{kind}科目的分录、期初、区间借贷合计、期末和逐行余额。"
        f"需要功能权限 {auth}，期间（period_from / period_to）与日期（date_from / date_to）二选一，按 next 翻页。"
    )


BANK_DIARY_DOC = _diary_doc("银行日记账", "银行", "GL040301")
CASH_DIARY_DOC = _diary_doc("现金日记账", "现金", "GL040101")

FUNDS_DAILY_DOC = op_doc(
    "查资金日报：一个日期各现金、银行科目的昨日余额、当日借方、当日贷方、余额和借贷笔数。"
    "需要功能权限 GL040501，不分页，超过 2000 行返回 400，请缩小科目级次。"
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
        description="本次查询的末级科目（按编码）：code、name、currency、期初、借贷合计、期末、line_count。每页都给全部。" + _MONEY,
    )
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分录：period、date、sign、no、entry、account、digest、debit、credit、dir、balance（滚动余额）、"
        "posted、票据列、contra、cashier、外币列。" + _MONEY,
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
        description="按科目编码排序：code、name、grade、leaf、currency、opening、debit、credit、closing、笔数及外币列。"
        "借方为正、贷方为负。" + _MONEY,
    )
