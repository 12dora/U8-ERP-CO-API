"""复合写入（POST /v1/co/transactions）的请求与响应模型。"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag

_FORBID = ConfigDict(extra="forbid")
_PASS = ConfigDict(extra="allow")

COMPOSE_MAX_STEPS = 20
STEP_AS_PATTERN = r"^[a-z][a-z0-9_]{0,31}$"

COMPOSE_HELP = (
    "在一个 U8 事务里按序执行多步写入，全部成功才提交，任一步失败整体回滚。"
    "steps 1 到 20 步（以桥配置上限为准），path 为不含 /v1/co/ 前缀的写路由名（不含 transactions），"
    "body 不带信封字段和 dry_run，可用 {\"$ref\":\"步骤名.路径\"} 引用前步结果，$ref 路径对应前步单独调用时的响应字段。"
    "错误体若带 rolled_back: true，优先于错误码表示整笔已回滚、未写入且幂等键已释放。"
)


class CoComposeStepIn(BaseModel):
    model_config = _FORBID
    path: str = Field(..., min_length=1, max_length=100, description="写路由名（不含 /v1/co/ 前缀，不能是 transactions）")
    alias_name: str | None = Field(
        None,
        alias="as",
        pattern=STEP_AS_PATTERN,
        description="可选步骤名（小写字母开头，32 字内，同请求内唯一），供后续步骤用 $ref 引用结果",
    )
    body: dict[str, Any] = Field(..., description="该步骤的请求体，不含 acc、year、operator、date、password、dry_run 等信封字段")


class CoComposeIn(CoAuth):
    steps: list[CoComposeStepIn] = Field(
        ...,
        min_length=1,
        max_length=COMPOSE_MAX_STEPS,
        description="按序执行的写入步骤，1 到 20 步（桥按配置上限复核）",
    )
    dry_run: DryRunFlag = False


class CoComposeStepOut(BaseModel):
    model_config = _PASS
    path: str = Field(description="步骤路由名")
    alias_name: str | None = Field(None, alias="as", serialization_alias="as", description="步骤名；未指定时省略")
    result: dict[str, Any] = Field(description="该步骤单独调用时的原样响应")


class CoComposeOut(BaseModel):
    model_config = _PASS
    ok: bool = Field(description="是否全部提交成功")
    steps: list[CoComposeStepOut] = Field(description="各步骤结果，按请求顺序")
    dry_run: Literal["rollback"] | None = Field(None, description='预演标识（"rollback"）；正式写入省略')
    warnings: list[str] | None = Field(
        None,
        description="预演的提醒码：number_may_skip（有新增、生单步骤占用了单号，U8 可能不退回）、locks_held（预演期间持有与正式写入"
        "相同的锁）；正式写入省略",
    )
