"""客户开票单位 customer_invoice_company_add、customer_invoice_company_delete、customer_invoice_company：
受控 SQL 写 sa_invoicecustomers，不走 EAI。

U8 客户 EAI 的修改会按单据重写整张开票单位表（缺子表时只留一条自身默认行并删掉其余），所以新增、删除、设默认都走这三条。
读取仍是档案种类 customer_invoice_company 的 get、list（只读）。
"""

from __future__ import annotations

from typing import Annotated

from pydantic import BaseModel, ConfigDict, Field, StrictBool, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arc import check_read_code
from u8co_api.co_models_arc_sa import INVOICE_COMPANY
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

# 编码两段都是客户编码（最长 20），整串 "<客户编码>:<开票单位编码>" 最长 41。
_CODE_MAX = 41
_CTRL = "\\x00-\\x1f\\x7f\\uFFFE\\uFFFF"
InvoiceCode = Annotated[
    str,
    Field(
        pattern=rf"^[^{_CTRL}]+$",
        min_length=3,
        max_length=_CODE_MAX,
        description="`<客户编码>:<开票单位编码>`，两段最长 20、20，首尾不能有空白，不含控制字符",
        examples=["C900001:C900002"],
    ),
]
_UFTS = Field(
    None,
    pattern=r"^[0-9]{1,19}$",
    description="客户当前 ufts（档案 get 返回的 pubufts 十进制串）；省略则不校验",
    examples=["7891234"],
)

CUSTOMER_INVOICE_COMPANY_ADD_HELP = op_doc(
    "给客户新增一个开票单位，code 写成 `<客户编码>:<开票单位编码>`，开票单位须是已有客户。"
    "客户尚无默认开票单位或 default 为 true 时，新行成为唯一默认。"
)

CUSTOMER_INVOICE_COMPANY_DELETE_HELP = op_doc(
    "删除客户的一个开票单位，用于回滚新增或清理多余行。expect.bdefault 必填；默认行不可删除，须先将默认设为其他行。"
)

CUSTOMER_INVOICE_COMPANY_HELP = op_doc(
    "将客户的指定开票单位设为默认，同客户其余行取消默认。"
    "expect.bdefault 必填；这一行已是唯一默认时返回 changed=false。"
)


class InvoiceAddExpect(BaseModel):
    model_config = ConfigDict(extra="forbid")
    customer_ufts: str | None = _UFTS


class InvoiceExpect(BaseModel):
    model_config = ConfigDict(extra="forbid")
    bdefault: StrictBool = Field(description="这一行当前的默认标志", examples=[False])
    customer_ufts: str | None = _UFTS


class _InvoiceIn(CoAuth):
    code: InvoiceCode
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"customer:{self.code.partition(':')[0]}"

    @model_validator(mode="after")
    def _check(self) -> _InvoiceIn:
        check_read_code(INVOICE_COMPANY, self.code, "code")
        return self


class ArcCustomerInvoiceCompanyAddIn(_InvoiceIn):
    default: StrictBool | None = Field(None, description="为 true 时新行成为唯一默认开票单位；省略等同 false")
    expect: InvoiceAddExpect | None = Field(None, description="可选，只收 customer_ufts")

    @field_validator("default", mode="before")
    @classmethod
    def _explicit_default(cls, value: object) -> object:
        # 省略时不进桥请求体；显式给出就必须是布尔值（null 不接受）。
        if value is None:
            raise ValueError("default 必须是布尔值")
        return value


class ArcCustomerInvoiceCompanyDeleteIn(_InvoiceIn):
    expect: InvoiceExpect = Field(description="这一行当前的 bdefault（必填）；customer_ufts 可选")


class ArcCustomerInvoiceCompanyIn(_InvoiceIn):
    expect: InvoiceExpect = Field(description="这一行当前的 bdefault（必填）；customer_ufts 可选")


class ArcCustomerInvoiceCompanyOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    code: Scalar = Field(None, description="请求里的 `<客户编码>:<开票单位编码>`")
    changed: bool | None = Field(None, description="是否写了库；重放、已是唯一默认时为 false")
    before: list[dict[str, Scalar]] | None = Field(None, description="修改前该客户全部开票单位行（code、bdefault）")
    after: list[dict[str, Scalar]] | None = Field(None, description="修改后（写后回读）该客户全部开票单位行")
