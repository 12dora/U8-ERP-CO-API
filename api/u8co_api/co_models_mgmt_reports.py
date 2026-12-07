"""经营管理查询 mgmt/sales、mgmt/arap、mgmt/cash_stock、mgmt/overview 的请求模型和接口说明。

公共字段（logins、fiscal_year、期间、consolidate）和响应信封在 co_models_mgmt。
"""

from __future__ import annotations

import calendar
import datetime as dt
from typing import Any, Literal

from pydantic import Field, StrictBool, StrictInt, field_validator

from u8co_api.co_clock import login_defaults
from u8co_api.co_models_mgmt import (
    META_OPTIONAL,
    META_REQUIRED,
    META_SKIP,
    MgmtCompareIn,
    MgmtIn,
)
from u8co_api.co_models_gl import DATE
from u8co_api.co_models_reports import Word

SalesDim = Literal["period", "customer", "inventory", "inventory_class", "person", "department"]
ArapSide = Literal["ar", "ap", "both"]
PurchaseSource = Literal["auto", "invoice", "receipt"]
CashSection = Literal["cash", "notes", "inventory", "production", "purchases"]
CASH_SECTIONS: tuple[str, ...] = ("cash", "notes", "inventory", "production", "purchases")
DEFAULT_BUCKETS = (30, 60, 90, 180)


def _distinct(values: list, what: str) -> list:
    if len(set(values)) != len(values):
        raise ValueError(f"{what} 不能重复")
    return values


def _real_date(value: str | None) -> str | None:
    if value is not None:
        try:
            dt.date.fromisoformat(value)
        except ValueError as exc:
            raise ValueError("日期无效") from exc
    return value


CLASS_GRADE_DOC = (
    "存货分类级次，1 到 9：分类维度、产量分类往上取到该级次的祖先分类（存货的分类比它浅时保持自己的分类）"
    "；缺省取存货自己的分类"
)
INV_CLASS_DOC = "存货分类编码前缀（含下级）：只统计存货分类编码以它开头的存货"


class MgmtSalesIn(MgmtCompareIn):
    group_by: list[SalesDim] = Field(
        default_factory=lambda: ["customer"],
        max_length=6,
        description="分组维度（不重复）：period 期间、customer 客户、inventory 存货、inventory_class 存货分类、person 业务员、"
        "department 部门；缺省按客户，空数组只出合计",
    )
    class_grade: StrictInt | None = Field(None, ge=1, le=9, description=CLASS_GRADE_DOC + "；也作用于 inventory 维度的分类编码")
    inv_class: Word | None = Field(None, description=INV_CLASS_DOC + "，收入行和成本行都按它过滤")
    top: StrictInt = Field(
        200, ge=1, le=500, description="每个账套按收入从高到低取前几组，1 到 500，缺省 200，其余并成 others"
    )
    include_unverified: StrictBool = Field(False, description="为 true 时含未复核的销售发票")

    @field_validator("group_by")
    @classmethod
    def _dims(cls, value: list[str]) -> list[str]:
        return _distinct(value, "group_by")

    def meta_mode(self) -> str:
        return META_OPTIONAL  # 数据来自销售发票，不需要总账数据水位


def default_as_of(fiscal_year: int, period: int) -> str:
    """往来截止日期的缺省值：period 的自然月末，晚于今天（配置时区）时取今天。"""
    last = dt.date(fiscal_year, period, calendar.monthrange(fiscal_year, period)[1]).isoformat()
    today = login_defaults()[0]
    return min(last, today)


class MgmtArapIn(MgmtIn):
    side: ArapSide = Field("both", description="ar 应收、ap 应付、both 两边（缺省）")
    as_of: str | None = Field(
        None,
        pattern=DATE,
        description="截止日期 yyyy-MM-dd（含当天），缺省为 period_to 的自然月末（晚于今天时取今天）",
    )
    buckets: list[StrictInt] = Field(
        default_factory=lambda: list(DEFAULT_BUCKETS),
        min_length=1,
        max_length=8,
        description="账龄分段的天数上限，严格递增，缺省 [30, 60, 90, 180]",
    )
    default_credit_days: StrictInt | None = Field(
        None, ge=0, le=3650, description="单据没有信用期时按几天算到期日，缺省同 arap_aging（0）"
    )
    top: StrictInt = Field(200, ge=1, le=500, description="每个账套按余额绝对值取前几个往来单位，1 到 500，缺省 200")

    @field_validator("as_of")
    @classmethod
    def _as_of(cls, value: str | None) -> str | None:
        return _real_date(value)

    @field_validator("buckets")
    @classmethod
    def _buckets(cls, value: list[int]) -> list[int]:
        if any(day < 1 or day > 3650 for day in value) or any(b <= a for a, b in zip(value, value[1:])):
            raise ValueError("buckets 必须是 1 到 3650 之间严格递增的天数")
        return value

    def sides(self) -> list[str]:
        return ["ar", "ap"] if self.side == "both" else [self.side]

    def meta_mode(self) -> str:
        return META_OPTIONAL  # 数据来自往来账，不需要总账数据水位

    def effective_as_of(self) -> str:
        return self.as_of or default_as_of(self.fiscal_year, self.period_to)

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period_from}-{self.period_to}-{self.side}"


class MgmtCashStockIn(MgmtIn):
    """资金与存货按 period_to 一个期间出具（桥的 mgmt/cash_stock 只按一个期间）；period_from 只为与其他报表同形。"""

    top: StrictInt = Field(200, ge=1, le=500, description="产量、采购排行每个账套取前几个，1 到 500，缺省 200")
    purchase_source: PurchaseSource = Field(
        "auto", description="采购取数：auto（有采购发票时取发票，否则取采购入库，缺省）、invoice 发票、receipt 采购入库"
    )
    include_unverified: StrictBool = Field(False, description="为 true 时产成品入库、采购入库含未审核单据")
    class_grade: StrictInt | None = Field(None, ge=1, le=9, description="产量的" + CLASS_GRADE_DOC)
    inv_class: Word | None = Field(None, description="只过滤产量：" + INV_CLASS_DOC)
    sections: list[CashSection] | None = Field(
        None,
        min_length=1,
        max_length=5,
        description="只出指定的段（不重复）：cash、notes、inventory、production、purchases；缺省五段全出。只要 production 时不需要总账权限",
    )

    @field_validator("sections")
    @classmethod
    def _sections(cls, value: list[str] | None) -> list[str] | None:
        return value if value is None else _distinct(value, "sections")

    def wanted(self) -> tuple[str, ...]:
        """要出的段（缺省全部）。"""
        return CASH_SECTIONS if self.sections is None else tuple(self.sections)

    def production_only(self) -> bool:
        return self.wanted() == ("production",)

    def meta_mode(self) -> str:
        return META_SKIP if self.production_only() else META_REQUIRED

    def cache_params(self) -> dict[str, Any]:
        """没带 sections 时不进缓存键（同没有这个字段之前的键）。"""
        params = super().cache_params()
        if self.sections is None:
            del params["sections"]
        return params

    def period_range(self) -> tuple[int, int] | None:
        return self.period_to, self.period_to


class MgmtOverviewIn(MgmtIn):
    as_of: str | None = Field(
        None,
        pattern=DATE,
        description="往来余额、账龄的截止日期 yyyy-MM-dd，缺省为 period_to 的自然月末（晚于今天时取今天）",
    )

    @field_validator("as_of")
    @classmethod
    def _as_of(cls, value: str | None) -> str | None:
        return _real_date(value)

    def meta_mode(self) -> str:
        return META_OPTIONAL  # 某一部分无权限时只缺这一部分，不因为读不到总账水位整体失败


SALES_SUMMARY = "查询销售与毛利"
SALES_HELP = (
    "按销售发票汇总所选期间的销售数量、收入和销售成本，算毛利和毛利率（只读）；group_by "
    "分组，compare 附对比期间。多个账套缺省合并并扣除公司间内部销售，consolidate=false "
    "不合并。"
)
ARAP_SUMMARY = "查询应收应付账期"
ARAP_HELP = (
    "按往来单位列出截至 as_of 的应收（应付）余额、账龄与逾期、账期指标（只读）。多个账套缺省合并并抵销公司间内部往来，"
    "consolidate=false 不合并。"
)
CASH_SUMMARY = "查询资金与存货"
CASH_HELP = (
    "按 period_to 一个会计期间出具资金、票据、存货、产量和采购（只读），sections "
    "可只要指定的段。多个账套缺省合并；合并的存货金额含未实现内部利润，未抵销。"
)
OVERVIEW_SUMMARY = "查询经营关键指标"
OVERVIEW_HELP = (
    "一次给出所选期间的关键指标：营业收入、毛利、净利润、货币资金、存货、应收应付与逾期、DSO、"
    "DPO（只读）。多个账套缺省合并，各指标口径同 mgmt/pnl、cash_stock、"
    "arap。"
)
