"""错误响应体 {"error": {...}} 的模型（OpenAPI 用）。co_models 原样再导出 ErrorBody、ErrorDetail。"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, ConfigDict, Field

_FORBID = ConfigDict(extra="forbid")


class ErrorDetail(BaseModel):
    model_config = _FORBID
    code: str = Field(description="错误码")
    message: str = Field(description="中文说明")
    retryable: bool = Field(
        description="true 表示请求没有执行，按 Retry-After 稍后可原样重发；其余（含 outcome_unknown）为 false，见错误码清单"
    )
    field: str | None = Field(
        None, description="出错的请求字段路径，点分、下标从 0 起，如 lines.0.cinvcode。只用于 400 和 409（桥给了时），未知时省略"
    )
    hint: str | None = Field(None, description="简短的中文修正提示。401、500 和没有提示时省略")
    detail: dict[str, Any] | None = Field(
        None,
        description="桥给的结构化补充，只用于 4xx（401 除外）和 504 outcome_unknown，内容随错误码而定；没有时省略",
    )
    step: int | None = Field(None, description="复合写入失败时的步骤下标（从 0 起）；非复合写入省略")
    path: str | None = Field(None, description="复合写入失败时的步骤路由；非复合写入省略")
    rolled_back: bool | None = Field(None, description="复合写入失败时是否已回滚；非复合写入省略")
    warnings: list[str] | None = Field(
        None, description="复合写入预演失败时的提醒码：number_may_skip（失败前可能已占用单号，U8 不退回）；没有时省略"
    )


class ErrorBody(BaseModel):
    model_config = _FORBID
    error: ErrorDetail = Field(description="错误")
