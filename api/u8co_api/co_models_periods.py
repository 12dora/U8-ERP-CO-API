"""月末结账 /v1/co/periods/close 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

PERIODS_CLOSE_SUMMARY = "月末结账"
PERIODS_CLOSE_HELP = (
    "结账或取消结账 U8 一个模块的一个月末期间，也可通过 through 将各模块逐月结账至指定期间。"
    "只对测试账套开放，取消结账只能取消最后一个已结账的期间。"
)


class PeriodsCloseIn(CoAuth):
    module: Literal["pu", "sa", "st", "ia", "ar", "ap", "gl"] | None = Field(
        None, description="模块：pu 采购、sa 销售、st 库存、ia 存货核算、ar 应收、ap 应付、gl 总账。through 为 true 时可省略"
    )
    fiscal_year: StrictInt = Field(..., ge=1000, le=9999, description="会计年度，4 位")
    period: StrictInt = Field(..., ge=1, le=12, description="期间（月份），1 到 12")
    action: Literal["close", "reopen"] = Field(..., description="close 结账，reopen 取消结账")
    through: StrictBool | None = Field(
        None, description="true：各已启用模块从最早年度起逐月结账至 fiscal_year 年 period 期，仅与 close 同时使用"
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _shape(self) -> PeriodsCloseIn:
        if self.through and self.action != "close":
            raise ValueError("through 仅可与 action=close 同时使用")
        if not self.through and self.module is None:
            raise ValueError("缺少 module（只有 through 为 true 时可以省略）")
        return self

    def audit_ref(self) -> str:
        return "through" if self.through else str(self.module)


class PeriodsCloseOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    module: Scalar = Field(None, description="模块（through 时没有）")
    action: Scalar = Field(None, description="close 或 reopen")
    fiscal_year: Scalar = Field(None, description="会计年度（through 时没有）")
    period: Scalar = Field(None, description="期间（through 时没有）")
    closed: bool | None = Field(None, description="操作后的结账状态：结账后 true，取消结账后 false（through 时没有）")
    through: list[dict[str, Any]] | None = Field(
        None, description="through 时结了账的期间，按执行顺序：[{module, fiscal_year, period}]"
    )
    count: int | None = Field(None, description="through 时结了账的期间数，没有需要结账的期间时为 0")
    warnings: list[str] | None = Field(
        None, description="提示，以提示码开头（目前只有 ia_opening_not_posted：存货核算未做期初记账仍结了账）；没有则省略"
    )
    ia_counts: dict[str, Any] | None = Field(
        None, description="存货核算有数据的月份：结账（取消结账）脚本的诊断计数，名称 → 行数。through 时在各项里"
    )
