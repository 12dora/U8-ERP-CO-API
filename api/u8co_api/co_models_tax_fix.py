"""销售发票行税额拆分修正 /v1/co/vouchers/tax_fix：按调用方给的无税金额改发票行的无税金额与税额，价税合计不变。

走专用受控 SQL，不走单据修改（vouchers/update）：U8 按无税金额重算时会改单价，这条路由只改金额拆分。
金额由调用方决定；桥只校验状态、expect 与取值范围，安全地写入并回读。
"""

from __future__ import annotations

from decimal import Decimal
from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Amount, Scalar

MAX_LINES = 200

TAX_FIX_HELP = op_doc(
    "修正蓝字销售发票行的无税金额与税额（税额 = 价税合计 − 无税金额），数量、价税合计、单价不变。"
    "发票须未应收审核且发票日期所在月份销售管理未结账，每行带 expect 当前值。"
)


def _cents(value: float, where: str) -> float:
    if Decimal(str(value)).as_tuple().exponent < -2:
        raise ValueError(f"{where} 最多两位小数")
    return value


class TaxFixExpect(BaseModel):
    model_config = ConfigDict(extra="forbid")
    imoney: Amount = Field(..., description="当前无税金额，最多两位小数")

    @field_validator("imoney")
    @classmethod
    def _imoney(cls, value: float) -> float:
        return _cents(value, "expect.imoney")


class TaxFixLineIn(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: int = Field(..., gt=0, le=_ID_MAX, strict=True, description="发票行主键 SaleBillVouchs.AutoID")
    imoney: Amount = Field(..., description="新的无税金额，最多两位小数")
    expect: TaxFixExpect = Field(..., description="当前值：{imoney}")

    @field_validator("imoney")
    @classmethod
    def _imoney(cls, value: float) -> float:
        return _cents(value, "imoney")


class VoucherTaxFixIn(CoAuth):
    type: Literal["sale_invoice"] = Field(..., description="单据类型，目前只收 sale_invoice")
    id: int = Field(..., gt=0, le=_ID_MAX, description="销售发票主键（SaleBillVouch.SBVID），1 到 2147483647")
    lines: list[TaxFixLineIn] = Field(
        ...,
        min_length=1,
        max_length=MAX_LINES,
        description="要改的行：1 到 200 行，id 不重复",
        examples=[[{"id": 900000011, "imoney": 1000.01, "expect": {"imoney": 1000.00}}]],
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"sale_invoice:{self.id}"

    @field_validator("lines")
    @classmethod
    def _unique(cls, value: list[TaxFixLineIn]) -> list[TaxFixLineIn]:
        ids = [line.id for line in value]
        if len(set(ids)) != len(ids):
            raise ValueError("lines 的 id 不能重复")
        return value


class VoucherTaxFixOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    type: Scalar = Field(None, description="单据类型")
    id: Scalar = Field(None, description="销售发票主键")
    code: Scalar = Field(None, description="发票号")
    changed: bool | None = Field(None, description="是否写了；请求的行都已是目标值时为 false")
    lines: list[dict[str, Any]] | None = Field(
        None,
        description="逐行结果：id、changed、before、after（imoney、itax、inatmoney、inattax）",
    )
