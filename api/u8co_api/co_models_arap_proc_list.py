"""应收 / 应付处理记录 /v1/co/arap/process/list（事件源）的请求和响应。

校验规则与桥的 ArapProcListReq 一致，响应放行桥多给的字段。两种用法：明细（缺省）按往来明细 Auto_ID 增量读处理行；
摘要（digest=true）按（处理方式、处理号）汇总指定期间的批次。金额是字符串（原币，两位小数）。
"""

from __future__ import annotations

from typing import Annotated, Any

from pydantic import BaseModel, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_reports import After

_ID_MAX = 2147483647
PROC_LIST_MAX = 500
Period = Annotated[StrictInt, Field(ge=1, le=12)]
Since = Annotated[str, Field(pattern=r"^[0-9]{1,10}$")]

PROC_LIST_SUMMARY = "查询处理记录"
PROC_LIST_HELP = (
    "列出应收或应付往来明细里的处理行（核销、转账、并账、汇兑损益、票据等），可用作事件源；digest=true "
    "返回批次摘要。只读；按 changed_since / after 分页增量，用作事件源时操作员须有全部数据权限。"
)


class CoArapProcListIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    changed_since: StrictInt | Since | None = Field(
        None, description="明细：上一轮的 watermark（十进制字符串或整数），只要 Auto_ID 更大的行；缺省 0 即全量"
    )
    after: StrictInt | After | None = Field(
        None, description="上一页响应的 next，原样传回：明细是整数 Auto_ID，摘要是字符串游标"
    )
    limit: StrictInt | None = Field(
        None, ge=1, le=PROC_LIST_MAX, description="每页条数（摘要是批数），1 到 500，明细缺省 100，摘要缺省 500"
    )
    keys_only: StrictBool | None = Field(None, description="明细：为 true 时每行只有 id、flag、style、code")
    open_only: StrictBool | None = Field(
        None, description="明细：只要登记期间未结账的行。缺省在 changed_since > 0 时为 true，否则 false"
    )
    digest: StrictBool | None = Field(None, description="为 true 时按（处理方式、处理号）返回期间摘要")
    fiscal_year: StrictInt | None = Field(
        None, ge=2000, le=2099, description="摘要：会计年度。缺省为登录日期（date）的年份；year 是账套库年度"
    )
    periods: list[Period] | None = Field(
        None, min_length=1, max_length=12, description="摘要：期间 1 到 12，不能重复。省略时取未结账期间"
    )

    @model_validator(mode="after")
    def _modes(self) -> CoArapProcListIn:
        digest = self.digest is True
        listed = ("changed_since", "keys_only", "open_only")
        summed = ("fiscal_year", "periods")
        for name in listed if digest else summed:
            if getattr(self, name) is not None:
                raise ValueError(f"digest=true 时不能带 {name}" if digest else f"digest=true 时才能带 {name}")
        if isinstance(self.changed_since, int) and not 0 <= self.changed_since <= _ID_MAX:
            raise ValueError("changed_since 必须在 0 到 2147483647 之间")
        if isinstance(self.changed_since, str) and int(self.changed_since) > _ID_MAX:
            raise ValueError("changed_since 必须在 0 到 2147483647 之间")
        self._after(digest)
        if self.periods is not None and len(set(self.periods)) != len(self.periods):
            raise ValueError("periods 不能重复")
        return self

    def _after(self, digest: bool) -> None:
        if self.after is None:
            return
        if digest and not isinstance(self.after, str):
            raise ValueError("digest=true 时 after 是上一页的 next（字符串）")
        if not digest and (not isinstance(self.after, int) or not 0 <= self.after <= _ID_MAX):
            raise ValueError("after 必须是上一页的 next（0 到 2147483647 的整数）")

    def audit_ref(self) -> str:
        return self.flag + (":digest" if self.digest else "")


class ProcPeriodOut(BaseModel):
    model_config = PASS
    year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="会计期间")


class CoArapProcListOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    flag: Scalar = Field(None, description="AR 或 AP")
    digest: Scalar = Field(None, description="摘要时为 true")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="明细：每项一条处理行（id、flag、style、code、partner、period 等）；digest=true 时每项一个批次摘要",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")
    watermark: Scalar = Field(None, description="明细：查询前已提交可见的最大 Auto_ID，十进制字符串")
    ident: Scalar = Field(None, description="明细：往来明细表的 IDENT_CURRENT，十进制字符串，不小于 watermark")
    periods: list[ProcPeriodOut] | None = Field(None, description="摘要：实际汇总的期间")
    open_periods: list[ProcPeriodOut] | None = Field(
        None, description="该侧未结账的期间（GL_mend，1 到 12 期，年度不晚于登录年度）"
    )
    last_closed: ProcPeriodOut | None = Field(None, description="最近一个已结账期间；没有为 null")
