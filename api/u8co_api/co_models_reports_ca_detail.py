"""成本明细报表 /v1/co/reports/cost_finished、cost_wip 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（本币，两位小数），数量、工时、单位成本是数字（六位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Annotated, Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_doctext import PAGE, op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_reports import After, Word

COST_FINISHED_SUMMARY = "完工产品成本明细"
COST_WIP_SUMMARY = "在产品成本明细"

_MAX_PERIODS = 3
_DB = "只查数据库，不调用 U8 组件"
_PERIODS = f"fiscal_year、period_from、period_to 必填，一次最多 {_MAX_PERIODS} 个会计期间"
_FILTERS = "inv 是产品存货编码，mo_code 是生产订单号，cost_center 是成本中心编码，都按完全相等匹配"
_BY = (
    "by 缺省 item：每个期间、成本核算对象、批号、成本项目一行（材料要素的成本项目是子件物料，item_code 是子件存货编码）；"
    "element 按成本要素汇总，不带 item_code、item_name"
)
_LIMIT = "limit 是每页行数（1 到 2000，缺省 500）；" + PAGE
_ORDER = "按期间、成本核算对象号、批号、成本项目、成本要素排序"
_PERM = "数据权限：存货（成本核算对象的产品）"
_EMPTY = "还没做成本计算的期间没有行；成本计算的期初行不返回"
_FIRST_PAGE = "合计只在第一页返回：带 after 的请求不返回 totals、element_names"

COST_FINISHED_DOC = op_doc(
    "查成本管理的完工产品成本明细：产品每个会计期间完工部分的成本构成。",
    ("用法", (_PERIODS, _FILTERS, _BY, _LIMIT)),
    (
        "规则",
        (
            "fin_qty 是该成本核算对象本期完工数量（同一对象的各行相同）；fin_amt 是完工成本（总成本减在产成本）；"
            "unit_amt 是单位完工成本（fin_amt / fin_qty，没有完工数量时为 null）；adj_amt 是调整金额",
            "缺省不含既没有完工数量、完工成本又为 0 的行（同 U8「完工产品成本明细表」）；include_zero 为 true 时全部列出",
            "totals 是全部符合条件的行（不只本页）：count、fin_qty（每个期间、成本核算对象、批号计一次）、fin_amt、adj_amt、"
            "elements（成本要素编码 → 完工成本）",
            _FIRST_PAGE,
            _ORDER + "；" + _EMPTY,
            _PERM,
            _DB,
        ),
    ),
)

COST_WIP_DOC = op_doc(
    "查成本管理的在产品成本明细：产品每个会计期间期末在产部分的成本构成，带在产数量和工时。",
    ("用法", (_PERIODS, _FILTERS, _BY, _LIMIT)),
    (
        "规则",
        (
            "wip_amt 是在产成本；wip_qty 是该成本核算对象本期在产数量（online_qty 在线数量 + completed_qty 在产完工数量），"
            "wip_hours 在产工时，labor_hours、machine_hours、mould_hours、other_hours 是人工、机器、模具、其他工时；"
            "数量和工时按成本核算对象记录，同一对象的各行相同，没有记录时为 null",
            "缺省不含在产成本和在产数量都为 0 的行（同 U8「在产品成本明细表」）；include_zero 为 true 时全部列出",
            "不含在产品专用材料剩余盘点：U8 报表选择计入时，材料成本会比本接口多出这部分",
            "totals 是全部符合条件的行（不只本页）：count、wip_qty（每个期间、成本核算对象、批号计一次）、wip_amt、"
            "elements（成本要素编码 → 在产成本）；在产是期末余额，查多个期间时合计是各期末相加",
            _FIRST_PAGE,
            _ORDER + "；" + _EMPTY,
            _PERM,
            _DB,
        ),
    ),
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


_ROW = (
    "period（yyyy-MM）、object_id（成本核算对象号）、batch、cost_center、cost_center_name、inv_code、inv_name、unit、"
    "mo_code、mo_line（生产订单行号）、element（成本要素编码）、item_code、item_name（by=element 时没有这两项）、"
)


class CostFinishedOut(_CaDetailOut):
    items: list[dict[str, Any]] | None = Field(
        None, description="本页的行：" + _ROW + "fin_qty、fin_amt、unit_amt（没有完工数量时为 null）、adj_amt"
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="全部符合条件的行，只在第一页返回：count、fin_qty（每个期间、成本核算对象、批号计一次）、fin_amt、"
        "adj_amt、elements（成本要素编码 → 完工成本）",
    )


class CostWipOut(_CaDetailOut):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="本页的行："
        + _ROW
        + "wip_amt、wip_qty、online_qty、completed_qty、wip_hours、labor_hours、machine_hours、mould_hours、other_hours",
    )
    totals: dict[str, Any] | None = Field(
        None,
        description="全部符合条件的行，只在第一页返回：count、wip_qty（每个期间、成本核算对象、批号计一次）、wip_amt、"
        "elements（成本要素编码 → 在产成本）",
    )
