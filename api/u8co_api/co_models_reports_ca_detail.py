"""成本明细报表 /v1/co/reports/cost_finished、cost_wip 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（本币，两位小数），数量、工时、单位成本是数字（六位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Annotated, Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_reports import After, Word

COST_FINISHED_SUMMARY = "完工产品成本明细"
COST_WIP_SUMMARY = "在产品成本明细"

_MAX_PERIODS = 3

COST_FINISHED_DOC = op_doc(
    "查成本管理的完工产品成本明细：产品每个会计期间完工部分的成本构成。"
    f"fiscal_year、period_from、period_to 必填，一次最多 {_MAX_PERIODS} 个期间，按 next 翻页。"
)

COST_WIP_DOC = op_doc(
    "查成本管理的在产品成本明细：产品每个会计期间期末在产部分的成本构成，带在产数量和工时。"
    f"fiscal_year、period_from、period_to 必填，一次最多 {_MAX_PERIODS} 个期间，按 next 翻页。"
)

CostCenter = Annotated[
    str,
    Field(max_length=40, pattern=r"^[^\x00-\x1f\x7f-\x9f]*[^\s\x00-\x1f\x7f-\x9f][^\x00-\x1f\x7f-\x9f]*$"),
]


class _CaDetailIn(CoAuth):
    fiscal_year: StrictInt = Field(..., ge=2000, le=2099, description="会计年度，2000 到 2099")
    period_from: StrictInt = Field(..., ge=1, le=12, description="起始期间，1 到 12")
    period_to: StrictInt = Field(
        ..., ge=1, le=12, description="截止期间，1 到 12，不小于 period_from；起止最多 3 个期间"
    )
    inv: list[Word] | None = Field(
        None, min_length=1, max_length=20, description="产品存货编码，1 到 20 个，每个 1 到 60 个字符"
    )
    mo_code: Word | None = Field(None, description="生产订单号，1 到 60 个字符")
    cost_center: CostCenter | None = Field(None, description="成本中心编码，1 到 40 个字符")
    by: Literal["item", "element"] | None = Field(None, description="item 按成本项目（缺省），element 按成本要素汇总")
    include_zero: StrictBool | None = Field(None, description="是否列出金额和数量都为 0 的行，缺省 false")
    after: After | None = Field(None, description="上一页响应的 next，原样传回；其他条件保持不变")
    limit: StrictInt | None = Field(None, ge=1, le=2000, description="每页行数，1 到 2000，缺省 500")

    @model_validator(mode="after")
    def _periods(self) -> _CaDetailIn:
        if self.period_from > self.period_to:
            raise ValueError("period_from 不能大于 period_to")
        if self.period_to - self.period_from >= _MAX_PERIODS:
            raise ValueError(f"一次最多查询 {_MAX_PERIODS} 个会计期间，请按期间分次查询")
        return self


class CostFinishedIn(_CaDetailIn):
    pass


class CostWipIn(_CaDetailIn):
    pass


class _CaDetailOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period_from: Scalar = Field(None, description="起始期间")
    period_to: Scalar = Field(None, description="截止期间")
    by: Scalar = Field(None, description="item 或 element")
    include_zero: Scalar = Field(None, description="是否列出金额和数量都为 0 的行")
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")
    element_names: dict[str, Any] | None = Field(
        None, description="totals.elements 里的成本要素编码 → 名称（如 0 材料费用、1 人工费用）。只在第一页返回"
    )


_ROW = "period、object_id、batch、成本中心、产品存货、mo_code、element、item_code（by=item 时）、"


class CostFinishedOut(_CaDetailOut):
    items: list[dict[str, Any]] | None = Field(
        None, description="本页的行：" + _ROW + "fin_qty、fin_amt、unit_amt、adj_amt"
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="全部符合条件的行，只在第一页返回：count、fin_qty、fin_amt、adj_amt、elements（成本要素编码 → 完工成本）",
    )


class CostWipOut(_CaDetailOut):
    items: list[dict[str, Any]] | None = Field(
        None, description="本页的行：" + _ROW + "wip_amt、wip_qty、online_qty、completed_qty、各类工时"
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="全部符合条件的行，只在第一页返回：count、wip_qty、wip_amt、elements（成本要素编码 → 在产成本）",
    )
