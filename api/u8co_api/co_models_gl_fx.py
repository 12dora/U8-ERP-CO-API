"""汇兑损益结转 /v1/co/gl/transfer/fx 的请求和响应。

字段名与桥一致，响应放行桥多给的字段。第二级写入：只对桥配置为测试账套（testAccounts）的账套开放。
"""

from __future__ import annotations

from pydantic import BaseModel, Field, StrictBool, StrictInt, StrictStr

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

FX_SUMMARY = "结转汇兑损益"
FX_HELP = (
    "按本期调整汇率重估外币科目的期末余额，生成汇兑损益凭证（同 U8「转账生成 - 汇兑损益」）"
    "。默认关闭，仅对测试账套开放；登录日期 date 须在该期间内，应收应付受控科目请用 arap/exchange_gain。"
)


class GlTransferFxIn(CoAuth):
    fiscal_year: StrictInt = Field(..., ge=1900, le=9999, description="会计年度，必须是登录日期（date）的年份")
    period: StrictInt = Field(..., ge=1, le=12, description="会计期间，1 到 12；登录日期必须在该期间内")
    accounts: list[StrictStr] | None = Field(
        None,
        min_length=1,
        max_length=200,
        description="要结转的外币末级科目编码；缺省为全部有外币核算的末级科目（应收、应付受控科目除外）",
    )
    by_person: StrictBool | None = Field(None, description="true：按人员辅助核算分别结转（U8 的「按人员」）")
    sign: StrictStr | None = Field(
        None, min_length=1, max_length=2, description="凭证类别字；缺省取 U8 汇兑损益结转定义上的类别"
    )
    no: StrictInt | None = Field(None, ge=1, le=32767, description="凭证号，只在手工编号的账套上可给；缺省取本期最大号 + 1")
    confirm_unposted: StrictBool | None = Field(
        None, description="true：之前月份有未记账凭证时照样结转（U8 的确认提示）"
    )
    allow_repeat: StrictBool | None = Field(None, description="true：本期已有汇兑损益凭证时仍允许再次生成")
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period}"


class GlFxLineOut(BaseModel):
    model_config = PASS
    entry: Scalar = Field(None, description="分录行号")
    account: Scalar = Field(None, description="科目编码")
    debit: Scalar = Field(None, description="借方金额（本位币）")
    credit: Scalar = Field(None, description="贷方金额（本位币）")
    currency: Scalar = Field(None, description="币种；汇兑损益科目行为空")
    fc_amount: Scalar = Field(None, description="外币金额（汇兑损益凭证为 0）")
    rate: Scalar = Field(None, description="汇率")


class GlTransferFxOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    kind: Scalar = Field(None, description="fx（汇兑损益结转）")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="会计期间")
    sign: Scalar = Field(None, description="凭证类别字")
    no: Scalar = Field(None, description="凭证号")
    voucher_date: Scalar = Field(None, description="凭证日期（登录日期）")
    lines: list[GlFxLineOut] | None = Field(None, description="凭证分录（U8 保存后回读）")
    count: Scalar = Field(None, description="分录行数")
    message: Scalar = Field(None, description="U8 保存后给的提示（如赤字提醒）；没有时省略")
