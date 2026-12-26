"""存货核算 /v1/co/ia/post、/v1/co/ia/period_end 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictInt, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

IA_POST_SUMMARY = "执行存货记账"
IA_POST_HELP = (
    "存货核算的正常单据记账（post）或恢复记账（unpost），按月处理（U8「正常单据记账」「恢复记账」）"
    "。默认关闭，仅对测试账套开放；按仓库核算、全月平均法等常规设置走复现脚本，其余已实测设置的记账（post）经 U8 组件执行，"
    "恢复记账（unpost）因 U8 没有可调用组件仍 409「接口暂不支持」。"
)
IA_PERIOD_END_SUMMARY = "执行期末处理"
IA_PERIOD_END_HELP = (
    "存货核算的期末处理（run）或取消期末处理（cancel）（U8「期末处理」「取消期末处理」）"
    "。默认关闭，仅对测试账套开放；按仓库核算、全月平均法等常规设置走复现脚本，其余已实测设置的期末处理（run）经 U8IARollup 执行（不代为记账，有未记账或未审核单据时 409），"
    "取消期末处理（cancel）因 U8 没有可调用组件仍 409「接口暂不支持」。"
)


class _IaMonth(CoAuth):
    fiscal_year: StrictInt = Field(..., ge=1000, le=9999, description="会计年度，4 位")
    period: StrictInt = Field(..., ge=1, le=12, description="期间（月份），1 到 12")
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period}"


class IaPostIn(_IaMonth):
    action: Literal["post", "unpost"] = Field(..., description="post 正常单据记账，unpost 恢复记账")
    on_uncosted: Literal["refuse", "skip"] | None = Field(
        None,
        description="仅与 post 同时使用。refuse（缺省）：存在 U8 无法确定成本的存货时整笔拒绝 409；skip：跳过此类存货，其余正常记账",
    )

    @model_validator(mode="after")
    def _shape(self) -> IaPostIn:
        if self.on_uncosted is not None and self.action != "post":
            raise ValueError("on_uncosted 仅可与 action=post 同时使用")
        return self


class IaPeriodEndIn(_IaMonth):
    action: Literal["run", "cancel"] = Field(..., description="run 期末处理，cancel 取消期末处理")


class IaOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    action: Scalar = Field(None, description="post、unpost、run 或 cancel")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="期间")
    counts: dict[str, Any] | None = Field(
        None, description="诊断计数：名称 → 行数（如 area 本次记账行数、restore_rows 本次恢复行数、subsidiary_month 该月明细账行数）"
    )
    warnings: list[str] | None = Field(None, description="组件返回的非阻断告警列表，没有时省略")
    message: str | None = Field(None, description="中文说明，例如没有需要记账（恢复）的单据")
