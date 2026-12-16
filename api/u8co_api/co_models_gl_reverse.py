"""总账红字冲销 /v1/co/gl/vouchers/reverse 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from pydantic import BaseModel, ConfigDict, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import DATE, PASS, GlKeyIn, Scalar

GL_REVERSE_HELP = (
    "把一张已记账的总账手工凭证复制成红字凭证（同 U8「冲销凭证」），金额取负，原凭证可跨年度。"
    "支持 allow_repeat 分次 / 再次冲销及 entries 部分冲销，voucher_date 所在期间须未结账。"
)


class GlReverseEntryIn(BaseModel):
    model_config = ConfigDict(extra="forbid")
    entry: StrictInt = Field(..., ge=1, le=10000, description="原凭证分录号（1 起）")
    amount: float | None = Field(None, gt=0, allow_inf_nan=False, description="可选，部分冲销的正数本币金额；省略表示整行冲销")
    fc: float | None = Field(None, gt=0, allow_inf_nan=False, description="可选，部分冲销的正数原币金额；省略按 amount 比例折算")
    qty: float | None = Field(None, gt=0, allow_inf_nan=False, description="可选，部分冲销的正数数量；省略按 amount 比例折算")

    @model_validator(mode="after")
    def _need_amount(self) -> GlReverseEntryIn:
        if (self.fc is not None or self.qty is not None) and self.amount is None:
            raise ValueError("指定 fc 或 qty 时必须同时指定 amount")
        return self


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
    allow_repeat: StrictBool | None = Field(None, description="true：允许对已冲销过的原凭证再次 / 分次冲销")
    entries: list[StrictInt | GlReverseEntryIn] | None = Field(
        None,
        min_length=2,
        max_length=1000,
        description="可选，部分冲销的分录列表（分录号整数或 {entry, amount?, fc?, qty?}），至少 2 行且借贷须平衡",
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
