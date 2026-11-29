"""汇兑损益结转 /v1/co/gl/transfer/fx 的请求和响应。

字段名与桥一致，响应放行桥多给的字段。第二级写入：只对桥配置为测试账套（testAccounts）的账套开放。
"""

from __future__ import annotations

from pydantic import BaseModel, Field, StrictBool, StrictInt, StrictStr

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

FX_SUMMARY = "汇兑损益结转"
FX_HELP = (
    "按 U8 的汇兑损益结转（总账「转账生成 - 汇兑损益」）生成本期汇兑损益凭证：外币科目的期末余额按本期调整汇率重估，"
    "差额转入汇兑损益科目。计算和保存都用 U8 自己的组件。\n\n"
    "**用法**\n"
    "- 登录日期 date 必须在该期间内：U8 以登录日期作为凭证日期（通常用期末那天登录）\n"
    "- accounts 缺省为全部有外币核算的末级科目（应收、应付受控科目除外）\n"
    "- sign 缺省取 U8 汇兑损益结转定义上的凭证类别\n"
    "- no 只在手工编号的账套上可给；缺省取本期该类别最大号 + 1\n"
    "- dry_run：U8 组件算完、分录核对完停在保存之前（validate 模式），分录在 detail.transfer.lines\n"
    "- 生成的凭证未审核、未记账：之后用 gl/vouchers/verify、gl/vouchers/post 审核、记账\n"
    "- 要重做时作废后删除：gl/vouchers/void、gl/vouchers/delete\n\n"
    "**规则**\n"
    "- 汇率取本期调整汇率；汇兑损益科目只能有一个，须为末级、无外币和数量核算\n"
    "- 凭证照 U8 标记：外部业务类型（coutsign）汇兑损益、外部业务号（coutno_id）\n"
    "- 保存经本机 U8 应用服务（U8FAGHttpPool），之后按外部业务号回读核对\n\n"
    "**限制**\n"
    "- 默认关闭：桥未开 enableReplicatedWrites 时 403 feature_disabled\n"
    "- 打开后只对桥配置的测试账套（testAccounts）开放（含预演）；其他账套 403 test_account_only，不登录 U8\n"
    "- 应收、应付受控科目不在总账结转：用 arap/exchange_gain\n"
    "- 预演也会消耗 U8 的一个外部业务号（不影响凭证）\n\n"
    "**权限**\n"
    "- 功能权限：U8「汇兑损益」转账生成（GL1508）和填制凭证（GL0201）\n"
    "- 数据权限同总账查询：结转的科目和每行分录的科目、辅助项，有一个没有查询权限就 403 no_permission（预演同样）\n\n"
    "**错误**\n"
    "- 400 bad_request：登录日期不在该期间内（消息带期间起止日期）、科目不可结转、自动编号的账套给了 no\n"
    "- 409 period_closed：该期间总账已结账\n"
    "- 409 state_mismatch：之前月份有未记账凭证（U8 的提示原话；确认后带 confirm_unposted=true 重试）\n"
    "- 409 state_mismatch：本期没有调整汇率、没有汇兑损益科目、所选科目余额为零、本期已做过汇兑损益结转\n"
    "- 409 u8_rejected：U8 拒绝保存（U8 的原话）\n"
    "- 502 u8_service_error：本机 U8 应用服务连不上或出错，未保存\n"
    "- 504 outcome_unknown：保存结果未知，先用 gl/vouchers/list 核对再决定是否重试"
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
