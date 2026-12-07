"""存货核算暂估成本录入 /v1/co/ia/estimate_cost 的请求和响应。校验规则与桥的 IaEstimateReq 一致，响应放行桥多给的字段。

复现 U8「存货核算 → 暂估成本录入」窗体自己的写 SQL（U8 没有对应组件）；第二级写入：只对桥配置为测试账套（testAccounts）的账套开放。
"""

from __future__ import annotations

import re
from decimal import Decimal
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictFloat, StrictInt, StrictStr, field_validator, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag

_OUT = ConfigDict(extra="allow")
_ID_MAX = 2147483647
LINE_MAX = 200
COST_SCALE = 10
AMOUNT_SCALE = 4
_NUMBER = re.compile(r"^[0-9]{1,12}(\.[0-9]{1,10})?\Z")
_Num = StrictInt | StrictFloat | StrictStr

ESTIMATE_SUMMARY = "录入暂估成本"
ESTIMATE_HELP = (
    "给未记账、未结算的普通采购入库单行录入暂估的不含税单价和金额（U8「暂估成本录入」），响应带改前的值，"
    "可据此恢复。默认关闭，仅对测试账套开放；已记账、已结算或不支持的入库单行 409。"
)


def _text(value: Any) -> str | None:
    """请求里数字的文本形式（与桥 IaEstimateReq.Text 一致）；负数、非有限数、非数字类型返回 None。"""
    if isinstance(value, bool):
        return None
    if isinstance(value, int):
        return str(value)
    if isinstance(value, float):
        if not (0 <= value < 1e13):
            return None
        return format(Decimal(repr(value)), "f")
    return value.strip() if isinstance(value, str) else None


def _check_number(value: Any, name: str, scale: int) -> Any:
    """非负数：最多 12 位整数，小数位不超过 scale，不带指数。"""
    text = _text(value)
    if text is None or _NUMBER.fullmatch(text) is None:
        raise ValueError(f"{name} 必须是非负数（最多 12 位整数）")
    if len(text.partition(".")[2]) > scale:
        raise ValueError(f"{name} 最多 {scale} 位小数")
    return value


class IaEstimateLineIn(BaseModel):
    model_config = ConfigDict(extra="forbid")
    inbound_line: StrictInt = Field(..., ge=1, le=_ID_MAX, description="采购入库单行 ID（RdRecords01.AutoID）")
    unit_cost: _Num = Field(..., description="不含税单价，≥ 0，最多 10 位小数，原样写入")
    amount: _Num | None = Field(None, description="不含税金额，最多 4 位小数，原样写入；省略按单价 × 数量取整到分")

    @field_validator("unit_cost")
    @classmethod
    def _cost(cls, value: Any) -> Any:
        return _check_number(value, "unit_cost", COST_SCALE)

    @field_validator("amount")
    @classmethod
    def _amount(cls, value: Any) -> Any:
        return None if value is None else _check_number(value, "amount", AMOUNT_SCALE)


class IaEstimateExpect(BaseModel):
    model_config = ConfigDict(extra="forbid")
    inbound_line: StrictInt = Field(..., ge=1, le=_ID_MAX, description="采购入库单行 ID，必须在 lines 里")
    unit_cost: _Num | None = Field(None, description="改前的单价；省略或 null 表示当前为空")
    amount: _Num | None = Field(None, description="改前的金额；省略或 null 表示当前为空")

    @field_validator("unit_cost")
    @classmethod
    def _cost(cls, value: Any) -> Any:
        return None if value is None else _check_number(value, "unit_cost", COST_SCALE)

    @field_validator("amount")
    @classmethod
    def _amount(cls, value: Any) -> Any:
        return None if value is None else _check_number(value, "amount", AMOUNT_SCALE)


class CoIaEstimateIn(CoAuth):
    lines: list[IaEstimateLineIn] = Field(..., min_length=1, max_length=LINE_MAX, description="要录入的入库单行")
    expect: list[IaEstimateExpect] | None = Field(None, max_length=LINE_MAX, description="改前的单价、金额，不符 409")
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _shape(self) -> CoIaEstimateIn:
        ids = [row.inbound_line for row in self.lines]
        if len(set(ids)) != len(ids):
            raise ValueError("lines 有重复的入库单行")
        if self.expect is not None:
            seen = [row.inbound_line for row in self.expect]
            if len(set(seen)) != len(seen):
                raise ValueError("expect 有重复的入库单行")
            if not set(seen) <= set(ids):
                raise ValueError("expect 里的入库单行不在 lines 中")
        return self

    def audit_ref(self) -> str:
        return f"lines:{len(self.lines)}"


class IaEstimatePrevious(BaseModel):
    model_config = _OUT
    unit_cost: float | None = Field(None, description="改前的不含税单价；从未录入为 null")
    amount: float | None = Field(None, description="改前的不含税金额；从未录入为 null")


class IaEstimateLineOut(BaseModel):
    model_config = _OUT
    inbound_line: int = Field(description="采购入库单行 ID")
    code: str | None = Field(None, description="入库单号")
    unit_cost: float | None = Field(None, description="写入后的不含税单价")
    amount: float | None = Field(None, description="写入后的不含税金额")
    previous: IaEstimatePrevious | None = Field(None, description="改前的值，用于恢复")


class CoIaEstimateOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已录入")
    lines: list[IaEstimateLineOut] = Field(default_factory=list, description="各行结果，顺序同请求")
