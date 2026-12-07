"""成本核算期间数据报表 /v1/co/reports/ca_inputs 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

工时、金额、系数都是数字（六位小数以内，U8 表上的列原名 → 数值）。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictInt, field_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import PASS, Scalar

CA_INPUTS_SUMMARY = "成本核算期间数据"

CaTable = Literal[
    "work_hours",
    "daily_hours",
    "labor",
    "overhead",
    "depreciation",
    "wip_fixed",
    "wip_variable",
    "distr_input",
    "product_qty",
]

CA_INPUTS_DOC = op_doc(
    "查成本管理某个会计期间的成本核算数据（工时、人工费用、制造费用、折旧、在产品约当、分配项目、完工产量）及成本计算、结账状态。"
    "tables 缺省读全部有权限的表，每张表按 limit 截断，没有权限的表列在 skipped。"
)


class CaInputsIn(CoAuth):
    fiscal_year: StrictInt | None = Field(
        None,
        ge=2000,
        le=2099,
        description="会计年度，2000 到 2099。缺省为登录日期（date）的年份；year 是账套库年度，不参与判断",
    )
    period: StrictInt | None = Field(
        None, ge=1, le=12, description="会计期间，1 到 12。缺省：会计年度是登录年度时取登录月份，否则取 12"
    )
    tables: list[CaTable] | None = Field(None, min_length=1, max_length=9, description="要读的表，不重复。缺省读全部有权限的表")
    limit: StrictInt | None = Field(None, ge=1, le=20000, description="每张表最多返回的行数，1 到 20000，缺省 5000")

    @field_validator("tables")
    @classmethod
    def _unique(cls, value: list[str] | None) -> list[str] | None:
        if value is not None and len(set(value)) != len(value):
            raise ValueError("tables 不能重复")
        return value


class CaInputsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="会计期间")
    status: dict[str, Any] | None = Field(
        None,
        description="calculated_through（最近一次成本计算到的期间 yyyy-MM，没算过为 null）、closed（该期间成本核算是否已结账）",
    )
    tables: dict[str, Any] | None = Field(
        None,
        description="表名 → { count（该期间全部行数）、rows（最多 limit 行，列见文档）}；values 是 U8 列原名 → 数值",
    )
    skipped: list[dict[str, Any]] | None = Field(
        None, description="没指定 tables 时因没有权限而跳过的表：{ table, reason: no_permission }"
    )
    warnings: list[str] | None = Field(None, description="读不到 U8 系统库会计期间时按自然月取工时日报的提醒")
