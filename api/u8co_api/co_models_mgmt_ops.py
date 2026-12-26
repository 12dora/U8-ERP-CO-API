"""经营管理 mgmt/ops（运营指标）的请求模型和接口说明。公共字段（logins、fiscal_year、期间、consolidate）和响应信封在 co_models_mgmt。"""

from __future__ import annotations

import calendar
import datetime as dt
from typing import Literal

from pydantic import Field, StrictInt, field_validator

from u8co_api.co_models_mgmt import META_SKIP, MgmtIn

OpsSection = Literal["inventory", "production", "quality", "purchase_delivery", "sales_delivery", "backlog"]
OPS_SECTIONS: tuple[str, ...] = (
    "inventory",
    "production",
    "quality",
    "purchase_delivery",
    "sales_delivery",
    "backlog",
)
DEFAULT_IDLE_DAYS = 180


class MgmtOpsIn(MgmtIn):
    """运营指标：所选期间（自然月）内的库存、生产、质量、采购与销售交付、在手订单。"""

    sections: list[OpsSection] | None = Field(
        None,
        min_length=1,
        max_length=6,
        description="只出哪几段（不重复）：inventory 库存呆滞、production 生产、quality 质量、purchase_delivery 采购交付、"
        "sales_delivery 销售交付、backlog 在手订单；缺省六段全出",
    )
    idle_days: StrictInt = Field(
        DEFAULT_IDLE_DAYS, ge=30, le=1095, description="呆滞判定天数（无出库天数），30 到 1095，缺省 180"
    )

    @field_validator("sections")
    @classmethod
    def _sections(cls, value: list[str] | None) -> list[str] | None:
        if value is not None and len(set(value)) != len(value):
            raise ValueError("sections 不能重复")
        return value

    def wanted(self) -> tuple[str, ...]:
        """要出的段（缺省全部），顺序固定。"""
        chosen = set(OPS_SECTIONS if self.sections is None else self.sections)
        return tuple(name for name in OPS_SECTIONS if name in chosen)

    def window(self) -> tuple[str, str]:
        """期间窗口：period_from 的月初到 period_to 的月末（yyyy-MM-dd）。"""
        last = calendar.monthrange(self.fiscal_year, self.period_to)[1]
        return dt.date(self.fiscal_year, self.period_from, 1).isoformat(), dt.date(self.fiscal_year, self.period_to, last).isoformat()

    def meta_mode(self) -> str:
        return META_SKIP  # 数据来自业务单据，不需要总账数据水位

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period_from}-{self.period_to}-{','.join(self.wanted())}"


OPS_SUMMARY = "查询运营指标"
OPS_HELP = (
    "一次给出所选期间的库存呆滞、生产、质量、采购与销售交付、在手订单（只读）。sections "
    "可只要指定的段；多个账套缺省合并且不做公司间抵销，某段读取失败时该段为 null 并写进 "
    "warnings。"
)
