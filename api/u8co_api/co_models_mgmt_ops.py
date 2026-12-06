"""经营管理 mgmt/ops（运营指标）的请求模型和接口说明。公共字段（logins、fiscal_year、期间、consolidate）和响应信封在 co_models_mgmt。"""

from __future__ import annotations

import calendar
import datetime as dt
from typing import Literal

from pydantic import Field, StrictInt, field_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models_mgmt import META_SKIP, MGMT_ERRORS, MGMT_USAGE, MgmtIn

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
        DEFAULT_IDLE_DAYS, ge=30, le=1095, description="多少天没有出库算呆滞，30 到 1095，缺省 180"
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


OPS_SUMMARY = "经营管理：运营指标"
OPS_HELP = op_doc(
    "一次给出所选期间的库存呆滞、生产、质量、采购与销售交付、在手订单（只读）。",
    ("用法", (*MGMT_USAGE, "sections 只出指定的段；idle_days 定义呆滞天数")),
    (
        "规则",
        (
            "期间窗口 = period_from 的月初到 period_to 的月末（自然月）；各段由对应的桥报表算出，逐账套读取，每个账套按段依次调用",
            "inventory：现存量的库存金额、呆滞金额与占比、库龄分段、呆滞金额最大的 10 个存货（库龄按登录日期算，不受窗口影响）",
            "production：产成品入库按月的数量和入库单张数（跨存货的数量直接相加，单位不同也相加，只作参考）；"
            "窗口内未关闭的生产订单行数、已入库达到订单数量的行数、完成率（合格入库合计 ÷ 订单数量合计）",
            "quality：来料检验、产品检验的检验单数、数量、合格率（合格单 ÷ 已判定单，让步按合格；未判定单不进分母）",
            "purchase_delivery：计划到货日在窗口内的采购订单行的准时到货率（准时 ÷ 已到货行）",
            "sales_delivery：预发货日在窗口内的销售订单行的准时发货率（准时 ÷ 已发货行）和准时足量率（足量且准时 ÷ 已发货行）",
            "backlog：未发货的在手销售订单金额合计与金额最大的 10 个客户（截至登录日期，不限窗口）",
            "百分比为百分数（保留两位小数），分母为 0 或金额被字段权限置空时为 null",
            "某一段读取失败时该账套的这一段为 null 并列入 warnings；生产、质量由两次读取组成，其中一次失败只缺那一部分；"
            "账套至少有一段成功才算成功，全部失败时同其他经营管理报表",
            "合并时各段的数量和金额按账套相加，百分比按合计重算，不做公司间抵销（见 notes）；有账套缺某一段时合并数不含该段",
            "不读总账数据水位；结果按请求缓存 60 秒（不完整的不缓存）；每个账套最多 8 次读取，账套多或超时时间短时用 sections 只要需要的段",
        ),
    ),
    ("错误", MGMT_ERRORS),
)
