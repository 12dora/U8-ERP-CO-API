"""采购类报表 /v1/co/reports/purchase_analysis、arrival_otif 的请求和响应（其余见 co_models_reports_pu_lists）。
字段名与桥一致，响应放行桥多给的字段。

金额是数字（本币，两位小数），数量是数字（六位小数）。两张报表都不分页：purchase_analysis 用 limit 截断，
arrival_otif 的分组和逾期明细各有上限。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import CodePrefix, Word, _real_date

_DATE_FROM = "起始日期 yyyy-MM-dd（含）"
_VENDOR = "供应商编码，1 到 20 个，每个 1 到 60 个字符"
_INV = "存货编码，1 到 20 个，每个 1 到 60 个字符"

PURCHASE_ANALYSIS_SUMMARY = "统计采购金额"
PURCHASE_ANALYSIS_DOC = op_doc(
    "按物料、供应商、月份汇总采购数量和金额，来源为采购发票（缺省）或已审核入库单；不分页，超过 limit 时截断。"
)

ARRIVAL_OTIF_SUMMARY = "统计到货及时率"
ARRIVAL_OTIF_DOC = op_doc(
    "已审核采购订单行按计划到货日统计准时、延迟、逾期未到，并列出逾期未到货的订单行（overdue_total 为逾期总数）。"
)


def _order(low: str, high: str | None) -> None:
    if high is not None and low > high:
        raise ValueError("date_from 不能晚于 date_to")


class _Range(CoAuth):
    date_from: str = Field(..., pattern=DATE, description=_DATE_FROM)

    @field_validator("date_from")
    @classmethod
    def _from(cls, value: str) -> str:
        _real_date(value)
        return value


class PurchaseAnalysisIn(_Range):
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省为 date")
    group_by: list[Literal["material", "vendor", "month"]] | None = Field(
        None,
        min_length=1,
        max_length=3,
        description="分组维度：material 物料、vendor 供应商、month 月份，1 到 3 个不重复，缺省 [material]",
    )
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    inv_class: CodePrefix | None = Field(None, description="存货分类编码前缀（含下级），1 到 40 位数字、字母、点或短横")
    vendor: list[Word] | None = Field(None, min_length=1, max_length=20, description=_VENDOR)
    source: Literal["invoice", "receipt"] | None = Field(
        None,
        description="invoice 采购发票（缺省）；receipt 已审核的采购入库单",
    )
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="返回的最多行数，1 到 1000，缺省 200")

    @field_validator("date_to")
    @classmethod
    def _to(cls, value: str | None) -> str | None:
        return _real_date(value)

    @field_validator("group_by")
    @classmethod
    def _distinct(cls, value: list[str] | None) -> list[str] | None:
        if value is not None and len(set(value)) != len(value):
            raise ValueError("group_by 不能重复")
        return value

    @model_validator(mode="after")
    def _range(self) -> PurchaseAnalysisIn:
        _order(self.date_from, self.date_to)
        return self


class ArrivalOtifIn(_Range):
    date_to: str | None = Field(None, pattern=DATE, description="计划到货日截止 yyyy-MM-dd（含），缺省不设上限")
    vendor: list[Word] | None = Field(None, min_length=1, max_length=20, description=_VENDOR)
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    group_by: Literal["vendor", "material", "none"] | None = Field(
        None,
        description="分组：vendor 供应商（缺省）、material 物料、none 不分组（只有合计）",
    )
    overdue_limit: StrictInt | None = Field(None, ge=1, le=200, description="逾期明细最多行数，1 到 200，缺省 50")

    @field_validator("date_to")
    @classmethod
    def _to(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> ArrivalOtifIn:
        _order(self.date_from, self.date_to)
        return self


class _Out(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期；arrival_otif 没给时为 null")
    group_by: Any = Field(None, description="实际使用的分组")
    truncated: Scalar = Field(None, description="是否因上限而没有返回全部行")
    totals: dict[str, Any] | None = Field(None, description="合计")


class PurchaseAnalysisOut(_Out):
    source: Scalar = Field(None, description="数据来源：invoice 或 receipt")
    count: Scalar = Field(None, description="返回的行数")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分组行：分组键（物料、供应商、month）、qty（无 material 分组时为 null）、amount、"
        "amount_tax（入库单口径为 null）、docs。金额为本币两位小数，数量六位小数",
    )


class ArrivalOtifOut(_Out):
    as_of: Scalar = Field(None, description="判断逾期的日期（登录日期）")
    arrival_basis: Scalar = Field(None, description="首次到货的取数口径：arrival_or_receipt（到货单与入库单取较早）")
    groups: list[dict[str, Any]] | None = Field(
        None,
        description="分组行：分组键（供应商或物料）、lines、arrived_lines、on_time、late、open_overdue、not_due。"
        "group_by=none 时为空",
    )
    overdue: list[dict[str, Any]] | None = Field(
        None,
        description="逾期未到货的订单行：po_code、vendor_name、inv_code、qty、arrived_qty、planned_date、days_overdue",
    )
    overdue_total: Scalar = Field(None, description="逾期未到货的订单行总数（可能大于 overdue 的行数）")
