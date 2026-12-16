"""应收 / 应付核销（arap/writeoff）和取消核销（arap/writeoff/cancel）。校验规则与桥的 ArapWriteoffReq、ArapUnwriteoffReq 一致。"""

from __future__ import annotations

from decimal import Decimal
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_dry import DryRunFlag

_FORBID = ConfigDict(extra="forbid")
# 响应模型保留桥多给的字段（co/bridge/CHECKLIST.md「响应与错误码」）。
_OUT = ConfigDict(extra="allow")
_ID_MAX = 2147483647
_AMOUNT_MAX = 10**12
_MAX_ITEMS = 50

ReceiptType = Literal["ar_receipt", "ar_refund", "ap_payment", "ap_refund"]
TargetType = Literal["sale_invoice", "ar_bill", "purchase_invoice", "ap_bill"]
_FLAG = {
    "ar_receipt": "AR",
    "ar_refund": "AR",
    "ap_payment": "AP",
    "ap_refund": "AP",
    "sale_invoice": "AR",
    "ar_bill": "AR",
    "purchase_invoice": "AP",
    "ap_bill": "AP",
}
_BILLS = frozenset({"ar_bill", "ap_bill"})

WRITEOFF_SUMMARY = "应收 / 应付核销"
WRITEOFF_HELP = (
    "用收（付）款单的一行对若干张销售发票、应收单（采购发票、应付单）核销，返回核销号 cancel_no。"
    "收付款单须已审核且有未核销余额；整张项由 U8 按行先后分摊，按行项（line_id）落在该行；核销日期取登录日期 date。"
)

CANCEL_SUMMARY = "取消应收 / 应付核销"
CANCEL_HELP = (
    "按核销号整批取消一次核销，把金额加回收付款单和被核销单据。"
    "已制单、所在期间已结账或其后还有其他处理的核销不能取消（409）。"
)


class WriteoffReceiptIn(BaseModel):
    model_config = _FORBID
    type: ReceiptType = Field(..., description="收款单 ar_receipt、客户退款单 ar_refund、付款单 ap_payment 或供应商退款单 ap_refund")
    id: int = Field(..., gt=0, le=_ID_MAX, description="收付款单主键 Ap_CloseBill.iID")
    line_id: int | None = Field(
        None, gt=0, le=_ID_MAX, description="收付款单表体行 Ap_CloseBills.ID；只有一行有未核销余额时可省略"
    )


class WriteoffItemIn(BaseModel):
    model_config = _FORBID
    type: TargetType = Field(
        ..., description="被核销单据：sale_invoice、ar_bill（应收）或 purchase_invoice、ap_bill（应付）"
    )
    id: int = Field(..., gt=0, le=_ID_MAX, description="单据主键（SBVID、PBVID 或 Ap_Vouch.Auto_ID）")
    line_id: int | None = Field(
        None,
        gt=0,
        le=_ID_MAX,
        description="发票表体行（往来明细 iBVid），金额落在该行，不超过该行余额；省略即按整张核销（U8 按行先后分摊）。"
        "账套核销方式不是按行核销（reports/options 的 writeoff_by_line 为 false）时只收与按行先后分摊相同的按行项，"
        "否则 409。同一张发票不能既有整张项又有按行项。应收单、应付单不能带",
    )
    amount: float = Field(
        ..., gt=0, le=_AMOUNT_MAX, allow_inf_nan=False, strict=True, description="本次核销金额（原币，即收付款单的币种），最多两位小数"
    )

    @field_validator("amount")
    @classmethod
    def _cents(cls, value: float) -> float:
        if Decimal(str(value)).as_tuple().exponent < -2:
            raise ValueError("amount 最多两位小数")
        return value

    @model_validator(mode="after")
    def _whole_bill(self) -> WriteoffItemIn:
        if self.type in _BILLS and self.line_id is not None:
            raise ValueError("应收单、应付单按整单核销，不能带 line_id")
        return self


class CoWriteoffIn(CoAuth):
    receipt: WriteoffReceiptIn = Field(..., description="收付款单及其一行")
    items: list[WriteoffItemIn] = Field(
        ..., min_length=1, max_length=_MAX_ITEMS, description="被核销的单据（或单据行），1 到 50 项；响应里同一张单据一项"
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _same_side(self) -> CoWriteoffIn:
        flag = _FLAG[self.receipt.type]
        seen: set[tuple[str, int, int | None]] = set()
        for item in self.items:
            if _FLAG[item.type] != flag:
                side = "应收侧只能核销销售发票和应收单" if flag == "AR" else "应付侧只能核销采购发票和应付单"
                raise ValueError(side)
            key = (item.type, item.id, item.line_id)
            if key in seen:
                raise ValueError("items 里有重复的单据行")
            seen.add(key)
            whole = (item.type, item.id, None)
            if (item.line_id is None and any(k[:2] == whole[:2] and k[2] is not None for k in seen)) or (
                item.line_id is not None and whole in seen
            ):
                raise ValueError("同一张单据不能既按整张又按行核销")
        return self

    def audit_ref(self) -> str:
        return f"{self.receipt.type}:{self.receipt.id}"


class WriteoffReceiptOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="收付款单类型")
    id: int = Field(description="Ap_CloseBill.iID")
    line_id: int = Field(description="实际核销的行 Ap_CloseBills.ID")
    code: str | None = Field(None, description="收付款单号")
    remaining: float = Field(description="该行核销后的未核销余额")


class WriteoffLineOut(BaseModel):
    model_config = _OUT
    line_id: int = Field(description="发票表体行")
    amount: float = Field(description="该行实际核销的金额")
    remaining: float = Field(description="该行核销后的未核销余额")


class WriteoffItemOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="单据类型")
    id: int = Field(description="单据主键")
    line_id: int | None = Field(
        None,
        description="核销时：金额只落在一行时的那一行，落在多行时不给（桥返回 null，HTTP API 省略该键，看 lines）；"
        "取消时：该发票行。应收单、应付单省略",
    )
    code: str | None = Field(None, description="单据号")
    amount: float = Field(description="本次核销金额（同一张单据合并后的合计）")
    remaining: float = Field(description="核销时：整张单据核销后的未核销余额；取消时：该行取消后的未核销余额")
    lines: list[WriteoffLineOut] | None = Field(None, description="核销时，发票各行实际核销的金额（按行项落在所给的行，整张项 U8 按行先后分摊）")


class CoWriteoffOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已核销")
    acc: str | None = Field(None, description="账套号")
    cancel_no: str = Field(description="U8 核销号（Ar_Detail / Ap_Detail.cCancelNo，HXAR… / HXAP…）")
    date: str = Field(description="核销日期（登录日期）")
    receipt: WriteoffReceiptOut
    items: list[WriteoffItemOut]


class CoWriteoffCancelIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    cancel_no: str = Field(
        ..., pattern=r"^HX(AR|AP)[0-9]{1,20}$", description="核销号（HXAR… / HXAP…），前缀须与 flag 一致"
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _same_flag(self) -> CoWriteoffCancelIn:
        if self.cancel_no[2:4] != self.flag:
            raise ValueError("cancel_no 与 flag 不一致（HXAR 是应收、HXAP 是应付）")
        return self

    def audit_ref(self) -> str:
        return self.cancel_no


class CancelLineOut(BaseModel):
    model_config = _OUT
    line_id: int = Field(description="收付款单表体行 Ap_CloseBills.ID")
    amount: float = Field(description="加回的金额")
    remaining: float = Field(description="取消后的未核销余额")


class CancelReceiptOut(BaseModel):
    model_config = _OUT
    type: str = Field(description="收付款单或退款单类型 ar_receipt / ar_refund / ap_payment / ap_refund")
    id: int = Field(description="Ap_CloseBill.iID")
    line_id: int | None = Field(None, description="只涉及一行时的行 Ap_CloseBills.ID")
    code: str | None = Field(None, description="收付款单号")
    remaining: float | None = Field(None, description="只涉及一行时，该行取消后的未核销余额")
    lines: list[CancelLineOut] = Field(default_factory=list, description="涉及的每一行")


class CoWriteoffCancelOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已取消")
    acc: str | None = Field(None, description="账套号")
    cancel_no: str = Field(description="已取消的核销号")
    flag: str = Field(description="AR 或 AP")
    receipt: CancelReceiptOut
    items: list[WriteoffItemOut] = Field(description="被核销单据的行：amount 是加回的金额，remaining 是取消后的未核销余额")
