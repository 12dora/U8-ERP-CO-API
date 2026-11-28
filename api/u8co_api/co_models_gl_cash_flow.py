"""总账现金流量录入 /v1/co/gl/vouchers/cash_flow 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from pydantic import BaseModel, ConfigDict, Field, model_validator

from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, GlCashFlowIn, GlKeyIn, Scalar

_FORBID = ConfigDict(extra="forbid")
_MAX_LINES = 50

GL_CASH_FLOW_HELP = (
    "整张替换一张已有总账凭证的现金流量（同 U8「现金流量录入修改」），经 U8 现金流量组件保存。\n\n"
    "**规则**\n"
    "- 凭证用 period、sign、no 定位（登录年度）；已审核、已出纳签字、已记账的凭证也可以改，凭证状态不变\n"
    "- lines 列出要带现金流量的分录（entry 是凭证行号，同 load 返回的 entry），每条 1 到 50 项；"
    "没列出的分录不再有现金流量，lines 为空数组时清空整张凭证的现金流量\n"
    "- cash_flow 的写法同新增凭证：item 是现金流量项目编码，debit 流入、credit 流出二选一，红字凭证用负数\n"
    "- U8 核对现金流量合计与凭证上现金科目的金额，不符时拒绝\n"
    "- 原币金额、数量的现金流量份额记 0\n\n"
    "**错误**\n"
    "- 404：凭证不存在\n"
    "- 409 state_mismatch：凭证已作废、正被他人编辑、凭证上没有该分录、现金流量项目不存在或已关闭\n"
    "- 409 period_closed：凭证所在月份总账已结账\n"
    "- 409 u8_rejected：U8 拒绝保存（说明里是 U8 的原文，如现金流量合计金额不符），没有任何改动"
)


class GlCashFlowLineIn(BaseModel):
    model_config = _FORBID
    entry: int = Field(..., ge=1, le=32767, description="凭证行号（分录序号 inid），同 load 返回的 entry")
    cash_flow: list[GlCashFlowIn] = Field(..., min_length=1, max_length=50, description="该分录的现金流量，1 到 50 项")


class GlCashFlowSetIn(GlKeyIn):
    lines: list[GlCashFlowLineIn] = Field(
        ...,
        max_length=_MAX_LINES,
        description="整张凭证的现金流量，最多 50 条分录；空数组清空",
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _unique(self) -> GlCashFlowSetIn:
        entries = [line.entry for line in self.lines]
        if len(entries) != len(set(entries)):
            raise ValueError("同一分录 entry 不能重复")
        return self


class GlCashFlowSetOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    period: Scalar = Field(None, description="会计期间")
    sign: Scalar = Field(None, description="凭证类别字")
    no: Scalar = Field(None, description="凭证号")
    entries: Scalar = Field(None, description="带现金流量的分录数")
    rows: Scalar = Field(None, description="现金流量行数")
