"""期间损益结转 /v1/co/gl/transfer/pnl、自定义转账 /v1/co/gl/transfer/custom 的请求和响应。

期间损益由 U8 组件生成（收入、支出各一张）、经本机 U8 应用服务保存；自定义转账由桥按定义计算、经本机 U8 应用服务保存。

字段名与桥一致，响应放行桥多给的字段。两条都是第二级写入：只对桥配置为测试账套（testAccounts）的账套开放。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import DATE, PASS, Scalar

PNL_SUMMARY = "结转期间损益"
PNL_HELP = (
    "按 U8 期间损益结转定义，将损益类末级科目结平，差额转入本年利润科目，收入、费用各生成一张凭证。"
    "默认关闭，仅对测试账套开放；本期已结转或总账已结账时 409。"
)
CUSTOM_SUMMARY = "执行自定义转账"
CUSTOM_HELP = (
    "按 U8 自定义转账定义生成凭证，每个转账序号一张，金额按定义的公式取已记账余额计算。默认关闭，"
    "仅对测试账套开放；全部定义被跳过或总账已结账时 409。"
)


class _TransferIn(CoAuth):
    fiscal_year: StrictInt = Field(..., ge=1900, le=9999, description="会计年度，必须是登录日期（date）的年份")
    period: StrictInt = Field(..., ge=1, le=12, description="会计期间，1 到 12")
    voucher_date: str | None = Field(
        None, pattern=DATE, description="凭证日期 yyyy-MM-dd，缺省取该期间最后一天；必须在该期间内"
    )
    exclude_existing: StrictBool | None = Field(
        None, description="true：核对模式，余额中扣除本期已生成的同类结转凭证（仅可与 dry_run 同时使用）"
    )
    allow_repeat: StrictBool | None = Field(None, description="true：本期已有同类结转凭证时仍允许再次生成")
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _shape(self) -> _TransferIn:
        if self.exclude_existing and not self.dry_run:
            raise ValueError("exclude_existing 仅可与 dry_run 同时使用（仅核对，不生成）")
        if self.voucher_date is not None and not self.voucher_date.startswith(f"{self.fiscal_year}-{self.period:02d}-"):
            raise ValueError("voucher_date 必须在 fiscal_year 年第 period 期内")
        return self

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period}"


class GlTransferPnlIn(_TransferIn):
    pass


class GlTransferCustomIn(_TransferIn):
    tran_id: str | None = Field(
        None, pattern=r"^[0-9A-Za-z]{1,20}$", description="仅生成指定的自定义转账序号（U8 的转账序号，如 0001）；缺省生成全部"
    )

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period}" + (f"-{self.tran_id}" if self.tran_id else "")


class GlTransferVoucherOut(BaseModel):
    model_config = PASS
    sign: Scalar = Field(None, description="凭证类别字")
    period: Scalar = Field(None, description="会计期间")
    no: Scalar = Field(None, description="凭证号")
    lines: Scalar = Field(None, description="分录行数")
    out_no: Scalar = Field(None, description="外部业务号（coutno_id）")
    digest: Scalar = Field(None, description="摘要")
    debit: Scalar = Field(None, description="借方合计")
    credit: Scalar = Field(None, description="贷方合计")
    tran_id: Scalar = Field(None, description="自定义转账的转账序号")
    pack: Scalar = Field(None, description="期间损益：income（收入）或 expense（费用）")


class GlTransferOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    kind: Scalar = Field(None, description="pnl（期间损益结转）或 custom（自定义转账）")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="会计期间")
    voucher_date: Scalar = Field(None, description="凭证日期")
    out_sign: Scalar = Field(None, description="凭证上的外部业务类型（coutsign）：期间损益 或 自定义转账")
    count: Scalar = Field(None, description="生成的凭证张数")
    vouchers: list[GlTransferVoucherOut] | None = Field(None, description="生成的凭证")
    skipped: list[dict[str, Any]] | None = Field(None, description="跳过的定义：[{tran_id, account, reason}]")
    existing: list[dict[str, Any]] | None = Field(None, description="期间损益补生成时本期已有的期间损益凭证：[{sign, no, pack}]")
    message: Scalar = Field(None, description="期间损益：U8 的提示（结转前的「…月之前有未记账凭证」、保存后的提示）；没有时省略")
