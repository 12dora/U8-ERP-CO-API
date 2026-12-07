"""销售毛利分析 /v1/co/reports/sales_margin 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（本币，两位小数），数量是数字（六位小数），毛利率是百分数（两位小数）。不翻页：items 按 limit 截取，totals 覆盖全部分组。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import CodePrefix, Word, _real_date

SALES_MARGIN_SUMMARY = "销售毛利分析"

SALES_MARGIN_DOC = op_doc(
    "销售发票的收入对销售出库成本，按客户、存货、部门、业务员分组算毛利；取不到成本的发票行单列，不混进毛利。不翻页，items 按 limit 截取。"
)

Dim = Literal["customer", "inventory", "department", "person"]
_CODES = "编码，1 到 20 个，每个 1 到 60 个字符"


class SalesMarginIn(CoAuth):
    date_from: str = Field(..., pattern=DATE, description="起始发票日期 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="截止发票日期 yyyy-MM-dd（含），缺省为登录日期（date）")
    group_by: list[Dim] | None = Field(
        None,
        max_length=4,
        description="分组维度，customer、inventory、department、person 中不重复的若干项，顺序即分组键的顺序。缺省 [customer]；[] 只出合计",
    )
    customer: list[Word] | None = Field(None, min_length=1, max_length=20, description="客户" + _CODES)
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="存货" + _CODES)
    inv_class: CodePrefix | None = Field(None, description="存货分类编码前缀（含下级），1 到 40 位数字、字母、点或短横")
    department: list[Word] | None = Field(None, min_length=1, max_length=20, description="部门" + _CODES)
    person: list[Word] | None = Field(None, min_length=1, max_length=20, description="业务员" + _CODES)
    include_unverified: StrictBool | None = Field(None, description="为 true 时连销售未复核的发票一起算。缺省只含已复核的")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="返回的最多分组数，1 到 1000，缺省 200")

    @field_validator("date_from", "date_to")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @field_validator("group_by")
    @classmethod
    def _unique(cls, value: list[str] | None) -> list[str] | None:
        if value is not None and len(set(value)) != len(value):
            raise ValueError("group_by 不能重复")
        return value

    @model_validator(mode="after")
    def _range(self) -> SalesMarginIn:
        if self.date_to is not None and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        return self


class SalesMarginOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="实际用的截止日期")
    group_by: list[str] | None = Field(None, description="实际用的分组维度")
    include_unverified: Scalar = Field(None, description="是否含未复核的发票")
    count: Scalar = Field(None, description="items 的行数")
    groups: Scalar = Field(None, description="全部分组数")
    truncated: Scalar = Field(None, description="为 true 时分组超过 limit，items 只是前 limit 组")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="分组键（customer_code、customer_name；inventory_code、inventory_name、inventory_std、unit；department_code、"
        "department_name；person_code、person_name）和 lines、qty、amount、amount_tax、costed_amount、cogs、gross、gross_pct、"
        "uncosted_lines、uncosted_amount、complete。金额为数字（本币，两位小数），数量为数字（六位小数）",
    )
    totals: dict[str, Any] | None = Field(None, description="全部分组的合计，字段同 items 的数值部分")
    masked_fields: list[str] | None = Field(
        None, description="操作员的字段权限遮掉了金额时列出被遮的字段，对应值为 null。没有被遮时省略"
    )
