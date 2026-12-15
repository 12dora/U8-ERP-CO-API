"""核销记录查询 /v1/co/reports/arap_writeoffs 的请求和响应。校验规则与桥的 ReportsArapWriteoffReq 一致，响应放行桥多给的字段。

金额是数字（原币，两位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import _AFTER, _NEXT, After, Word, _real_date

_FORBID = ConfigDict(extra="forbid")
_ID_MAX = 2147483647
_RECEIPT = {"AR": "ar_receipt", "AP": "ap_payment"}
_TARGETS = {"AR": ("sale_invoice", "ar_bill"), "AP": ("purchase_invoice", "ap_bill")}

WRITEOFFS_SUMMARY = "列出核销记录"
WRITEOFFS_HELP = op_doc(
    "按核销号列出应收（AR）或应付（AP）的核销批次，含冲销的单据行和能否取消核销；包括 U8 客户端做的核销。"
)


class WriteoffReceiptRef(BaseModel):
    model_config = _FORBID
    type: Literal["ar_receipt", "ap_payment"] = Field(..., description="flag=AR 时 ar_receipt，AP 时 ap_payment")
    id: StrictInt = Field(..., gt=0, le=_ID_MAX, description="收付款单主键 Ap_CloseBill.iID")


class WriteoffTargetRef(BaseModel):
    model_config = _FORBID
    type: Literal["sale_invoice", "ar_bill", "purchase_invoice", "ap_bill"] = Field(
        ..., description="flag=AR 时 sale_invoice / ar_bill，AP 时 purchase_invoice / ap_bill"
    )
    id: StrictInt = Field(..., gt=0, le=_ID_MAX, description="单据主键（SBVID、PBVID 或 Ap_Vouch.Auto_ID）")


class ReportWriteoffsIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    partner: Word | None = Field(None, description="客户或供应商编码等于")
    receipt: WriteoffReceiptRef | None = Field(None, description="只看这张收付款单的核销；与 receipt_code 二选一")
    receipt_code: Word | None = Field(None, description="收付款单号等于；与 receipt 二选一")
    target: WriteoffTargetRef | None = Field(None, description="只看核销了这张单据的批次；与 target_code 二选一")
    target_code: Word | None = Field(None, description="被核销单据的单号等于；与 target 二选一")
    date_from: str | None = Field(None, pattern=DATE, description="登记日期下限 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="登记日期上限 yyyy-MM-dd（含）")
    cancel_no: str | None = Field(
        None, pattern=r"^HX(AR|AP)[0-9]{1,20}$", description="核销号（HXAR… / HXAP…），前缀须与 flag 一致"
    )
    after: After | None = Field(None, description=_AFTER)
    limit: StrictInt | None = Field(None, ge=1, le=200, description="每页批数，1 到 200，缺省 50")

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _consistent(self) -> ReportWriteoffsIn:
        if self.receipt is not None and self.receipt_code is not None:
            raise ValueError("receipt 和 receipt_code 只能给一个")
        if self.target is not None and self.target_code is not None:
            raise ValueError("target 和 target_code 只能给一个")
        if self.receipt is not None and self.receipt.type != _RECEIPT[self.flag]:
            raise ValueError(f"flag={self.flag} 时 receipt.type 只能是 {_RECEIPT[self.flag]}")
        if self.target is not None and self.target.type not in _TARGETS[self.flag]:
            raise ValueError(f"flag={self.flag} 时 target.type 只能是 {' 或 '.join(_TARGETS[self.flag])}")
        if self.cancel_no is not None and self.cancel_no[2:4] != self.flag:
            raise ValueError("cancel_no 与 flag 不一致（HXAR 是应收、HXAP 是应付）")
        if self.date_from and self.date_to and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        return self

    def audit_ref(self) -> str:
        return self.cancel_no or self.flag


class ReportWriteoffsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    flag: Scalar = Field(None, description="AR 或 AP")
    next: Scalar = Field(None, description=_NEXT)
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每批一项：cancel_no、date、year、period、partner、currency、operator、receipt、targets、amount、"
        "gl_voucher、voucher、cancellable、reason",
    )
