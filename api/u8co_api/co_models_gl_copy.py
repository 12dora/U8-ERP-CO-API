"""总账复制凭证 /v1/co/gl/vouchers/copy 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from pydantic import BaseModel, Field

from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import DATE, PASS, GlKeyIn, Scalar, Sign

GL_COPY_HELP = (
    "将一张凭证的分录复制为新的总账手工凭证，copies 可一次复制多份，源凭证不变。源凭证所在月份已结账时必须提供新的 "
    "voucher_date；新凭证未审核、未记账。"
)


class GlCopyIn(GlKeyIn):
    voucher_date: str | None = Field(
        None,
        pattern=DATE,
        description="新凭证日期，yyyy-MM-dd（date 是登录日期，不能代替它）。缺省取源凭证日期；必须在登录年度内",
    )
    sign_to: Sign | None = Field(None, description="新凭证的类别字。缺省同源凭证")
    copies: int | None = Field(None, ge=1, le=20, description="复制份数，1 到 20，缺省 1")
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"{self.period}-{self.sign}-{self.no}x{self.copies or 1}"


class GlCopiedOut(BaseModel):
    model_config = PASS
    no: Scalar = Field(None, description="新凭证号")


class GlCopySourceOut(BaseModel):
    model_config = PASS
    period: Scalar = Field(None, description="源凭证的会计期间")
    sign: Scalar = Field(None, description="源凭证的类别字")
    no: Scalar = Field(None, description="源凭证号")


class GlCopyOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    period: Scalar = Field(None, description="新凭证的会计期间")
    sign: Scalar = Field(None, description="新凭证的类别字")
    created: list[GlCopiedOut] = Field(default_factory=list, description="新凭证号，按生成顺序")
    source: GlCopySourceOut | None = Field(None, description="源凭证")
