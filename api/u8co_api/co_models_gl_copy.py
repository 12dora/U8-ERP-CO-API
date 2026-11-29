"""总账复制凭证 /v1/co/gl/vouchers/copy 的请求和响应。字段名与桥一致，响应放行桥多给的字段。"""

from __future__ import annotations

from pydantic import BaseModel, Field

from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import DATE, PASS, GlKeyIn, Scalar, Sign

GL_COPY_HELP = (
    "把一张凭证的分录复制成新的总账手工凭证，可一次复制多份（同 U8 填制凭证里的「复制凭证」）。\n\n"
    "**规则**\n"
    "- 源凭证用 period、sign、no 定位（登录年度）；可以是已审核、已记账、已出纳签字或其它模块生成的凭证，源凭证不变\n"
    "- 复制科目、摘要、借贷金额、数量、币种、汇率、辅助核算、结算方式、票号和现金流量项目\n"
    "- 不复制自定义项、备注、业务员，以及来源模块的关联（应收、应付、存货核算的单据号）；新凭证是总账手工凭证\n"
    "- 新凭证未审核、未出纳签字、未记账，制单人是登录操作员；凭证号按期间和类别编号：自动编号由 U8 取，"
    "手工编号取本期该类别最大号 + 1\n"
    "- voucher_date 缺省取源凭证日期；源凭证所在月份已结账时必须给出新日期（400）；新日期必须在登录年度内、期间未结账\n"
    "- sign_to 缺省同源凭证\n"
    "- copies 为 2 以上时一份一份顺序保存，第一份失败时没有任何改动\n"
    "- 凭证的检查同新增：科目、辅助核算、现金流量平衡、制单序时\n\n"
    "**错误**\n"
    "- 409：源凭证已作废；分录不能原样复制（科目已封存、辅助核算有变等）；第 2 份起失败时前面的凭证已保存，"
    "detail.created 列出已生成的凭证号\n"
    "- 502 u8_service_error：连不上本机 U8 应用服务或登录失效，未保存\n"
    "- 504 outcome_unknown：U8 保存后已自己提交，先 load 或 list 核对再重试"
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
