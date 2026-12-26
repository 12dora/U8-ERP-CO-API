"""质量统计报表 /v1/co/reports/qm_indicators、qm_pass_rate 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

数量是数字（六位小数）。来料检验单（QM03）和产品检验单（QM04）分开统计，kind 必填。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import CodePrefix, Word, _real_date

Kind = Literal["incoming", "product"]
GroupBy = Literal["month", "vendor", "inventory"]

_KIND = "incoming 来料检验单（QM03）、product 产品检验单（QM04）"
_UNVERIFIED = "为 true 时连未审核的检验单一起算。缺省只含已审核（审核人非空）"
_LIMIT = "最多返回的行数，1 到 1000，缺省 200"
_QTY = "数量为数字（六位小数）"

QM_INDICATORS_SUMMARY = "统计检验指标"
QM_INDICATORS_DOC = op_doc(
    "按存货和检验指标统计来料或产品检验单的检验行数、数值分布、不良行数和逐月走势。kind、date_from 必填，只含已审核的检验单。"
)

QM_PASS_RATE_SUMMARY = "统计检验合格率"
QM_PASS_RATE_DOC = op_doc(
    "按月份、供应商（仅来料）或存货统计来料或产品检验单的单数和各类数量，不含比率。kind、date_from 必填，只含已审核的检验单。"
)


class _QmIn(CoAuth):
    kind: Kind = Field(..., description=_KIND)
    date_from: str = Field(..., pattern=DATE, description="起始日期 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省为 date")
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="存货编码，1 到 20 个")
    inv_class: CodePrefix | None = Field(None, description="存货分类编码前缀（含下级），1 到 40 位数字、字母、点或短横")
    vendor: list[Word] | None = Field(
        None,
        min_length=1,
        max_length=20,
        description="供应商编码，1 到 20 个，仅可与 kind=incoming 同时使用",
    )
    include_unverified: StrictBool | None = Field(None, description=_UNVERIFIED)
    limit: StrictInt | None = Field(None, ge=1, le=1000, description=_LIMIT)

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _pairs(self) -> _QmIn:
        if self.date_to is not None and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        if self.vendor is not None and self.kind != "incoming":
            raise ValueError("vendor 仅可与 kind=incoming 同时使用")
        return self

    def audit_ref(self) -> str:
        return self.kind


class QmIndicatorsIn(_QmIn):
    guide: list[Word] | None = Field(None, min_length=1, max_length=20, description="检验指标编码，1 到 20 个")


class QmPassRateIn(_QmIn):
    group_by: GroupBy | None = Field(
        None,
        description="month 按月份（缺省）、vendor 按供应商（只限 kind=incoming）、inventory 按存货",
    )

    @model_validator(mode="after")
    def _group(self) -> QmPassRateIn:
        if self.group_by == "vendor" and self.kind != "incoming":
            raise ValueError("group_by=vendor 仅可与 kind=incoming 同时使用")
        return self


class _Out(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    kind: Scalar = Field(None, description="检验单类型")
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期")
    include_unverified: Scalar = Field(None, description="是否含未审核的检验单")
    count: Scalar = Field(None, description="本次返回的行数")
    truncated: Scalar = Field(None, description="为 true 表示还有更多行，缩小范围或加大 limit")


class QmIndicatorsOut(_Out):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每个（存货、指标）一行：inv_code、guide_code、n、numeric_n、mean、min、max、stdev、bad_n、months、bad_batches 等。" + _QTY,
    )


class QmPassRateOut(_Out):
    group_by: Scalar = Field(None, description="分组方式")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分组键（month、vendor_code 或 inv_code）加 docs、pass_docs、fail_docs、undecided_docs、concession_docs 和各类数量。"
        + _QTY,
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="全部分组的合计，度量同 items，不受 limit 影响",
    )
