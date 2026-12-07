"""总账红字冲销 /v1/co/gl/vouchers/reverse 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from pydantic import BaseModel, Field

from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import DATE, PASS, GlKeyIn, Scalar

GL_REVERSE_HELP = (
    "把一张已记账的总账手工凭证复制成红字凭证（同 U8「冲销凭证」），金额取负，原凭证可跨年度。"
    "同一张原凭证不能重复冲销，voucher_date 所在期间须未结账。"
)


class GlReverseIn(GlKeyIn):
    fiscal_year: int | None = Field(
        None,
        ge=1900,
        le=9999,
        description="原凭证的会计年度。缺省为登录日期（date）的年份；不能晚于它",
    )
    voucher_date: str | None = Field(
        None,
        pattern=DATE,
        description="红字凭证日期，yyyy-MM-dd。缺省为登录日期；必须在登录年度内，不早于原凭证日期",
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        year = f"{self.fiscal_year}:" if self.fiscal_year is not None else ""
        return f"{year}{self.period}-{self.sign}-{self.no}"


class GlReversedOut(BaseModel):
    model_config = PASS
    fiscal_year: Scalar = Field(None, description="原凭证的会计年度")
    period: Scalar = Field(None, description="原凭证的会计期间")
    sign: Scalar = Field(None, description="原凭证的类别字")
    no: Scalar = Field(None, description="原凭证号")
    out_no: Scalar = Field(None, description="原凭证的外部业务号（coutno_id），红字凭证的 cblueoutno_id 指向它")
    out_no_assigned: Scalar = Field(None, description="原凭证原来没有外部业务号、本次照 U8 取号补上时为 true")


class GlReverseOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    fiscal_year: Scalar = Field(None, description="红字凭证的会计年度")
    period: Scalar = Field(None, description="红字凭证的会计期间")
    sign: Scalar = Field(None, description="红字凭证的类别字")
    no: Scalar = Field(None, description="红字凭证号")
    voucher_date: Scalar = Field(None, description="红字凭证日期")
    lines: Scalar = Field(None, description="红字凭证的分录行数")
    out_no: Scalar = Field(None, description="红字凭证的外部业务号")
    reversal_of: GlReversedOut | None = Field(None, description="被冲销的原凭证")
