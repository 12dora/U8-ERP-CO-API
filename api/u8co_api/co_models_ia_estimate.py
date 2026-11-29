"""存货核算暂估成本录入 /v1/co/ia/estimate_cost 的请求和响应。校验规则与桥的 IaEstimateReq 一致，响应放行桥多给的字段。

复现 U8「存货核算 → 暂估成本录入」窗体自己的写 SQL（U8 没有对应组件）；第二级写入：只对桥配置为测试账套（testAccounts）的账套开放。
"""

from __future__ import annotations

import re
from decimal import Decimal
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictFloat, StrictInt, StrictStr, field_validator, model_validator

from u8co_api.co_doctext import op_doc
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
ESTIMATE_HELP = op_doc(
    "给未记账、未结算的普通采购入库单行录入暂估的不含税单价和金额（U8「存货核算 → 暂估成本录入」，在正常单据记账之前做）。",
    (
        "用法",
        (
            "lines：1 到 200 行 {inbound_line, unit_cost, amount?}；inbound_line 是采购入库单行 ID（RdRecords01.AutoID），"
            "unit_cost 是不含税单价（≥ 0，最多 10 位小数，原样写入，请按账套的存货单价小数位给）",
            "amount 是不含税金额（最多 4 位小数）：省略按单价 × 数量四舍五入到分；给了就原样写入，不与单价 × 数量比较",
            "同一调用的各行一起成功或一起失败；响应 lines[].previous 是改前的单价和金额（从未录入为 null）",
            "expect：[{inbound_line, unit_cost?, amount?}]，改前的单价、金额；与当前不符 409 state_mismatch，"
            "不写或写 null 表示当前为空；只检查列出的行",
            "恢复：把 previous 作为 unit_cost / amount 再调一次，各列回到原样；改前没有值（previous 为 null）的行，"
            "要清空只能在 U8 客户端做",
            "dry_run：事务里执行后回滚（rollback 模式）",
        ),
    ),
    (
        "规则",
        (
            "与 U8 窗体同一组语句：入库单表头备注自赋值（推进表头时间戳）、行上写不含税单价 iUnitCost、暂估单价 faCost、"
            "不含税金额 iPrice 和暂估金额 iAPrice，再调存储过程 Pu_WBRkdCostPrice 按单价和金额重算该行的税额、价税合计和原币各列",
            "一个事务里先加锁读行和表头，写之后回读核对（单价、金额、税额与价税合计），不一致整笔回滚",
            "写之前先在事务里把当前值按同一套语句写回一遍，相关列必须与原样完全相同（保证 previous 可恢复），否则 409",
        ),
    ),
    (
        "限制",
        (
            "第二级写入，默认关闭：桥未开 enableReplicatedWrites 时 403 feature_disabled；"
            "打开后只对桥配置的测试账套（testAccounts）开放，其他账套 403 test_account_only，不登录 U8",
            "只支持普通采购的采购入库单行（赠品、副产品、委外加工、受托代销虚拟入库、外币而没有币种档案的、数量不为正的行不支持），"
            "这些行 409「该入库单不支持接口录入暂估成本」",
            "仓库必须参与存货核算；行必须未记账、没有采购结算",
        ),
    ),
    (
        "权限",
        (
            "功能权限：暂估成本录入 IA0020（不连带单据记账 IA2004 等）",
            "数据权限：入库单的仓库和行的存货（403）",
        ),
    ),
    (
        "错误",
        (
            "404 not_found：入库单行不存在",
            "409 state_mismatch：已记账、已结算、不支持的单据、expect 不符（detail.current 给当前值）、当前值无法保证恢复",
            "409 period_closed：单据日期所在的存货核算月份已结账",
            "409 u8_rejected：重算税额失败或写后核对不一致（已回滚）",
            "504 outcome_unknown：已提交但回读不一致，先核对再决定是否重发",
        ),
    ),
    ("相关", ("正常单据记账：ia/post", "入库单读取：vouchers/load 的 purchase_in")),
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
