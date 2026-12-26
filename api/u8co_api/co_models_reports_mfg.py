"""生产类报表 /v1/co/reports/production_daily、mo_progress、mo_consumption、mo_lines、mo_allocations、material_check
的请求和响应。字段名与桥一致，响应放行桥多给的字段。

数量是数字（六位小数）。前三张是聚合结果，没有游标：超过 limit 时 truncated 为 true；
mo_lines 按订单行、mo_allocations 按子件行翻页（after / next）。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    StrictBool,
    StrictFloat,
    StrictInt,
    field_validator,
    model_validator,
)

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_mo import check_qty
from u8co_api.co_models_reports import After, CodePrefix, Word, _check_span, _real_date

_QTY = "数量为数字（存货主计量单位，六位小数）"
_TRUNCATED = "为 true 时表示结果超过 limit 已截断；请缩小区间或增加过滤条件"
_CODES = "1 到 20 个，每个 1 到 60 个字符"
_CLASS = "存货分类编码前缀（含下级），1 到 40 位数字、字母、点或短横"


class _Range(CoAuth):
    date_from: str = Field(..., pattern=DATE, description="起始日期 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省为 date")

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _order(self) -> _Range:
        if self.date_to is not None and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        return self


class ProductionDailyIn(_Range):
    group_by: Literal["day", "month"] | None = Field(None, description="day 按日、month 按月，缺省 day")
    by: Literal["product", "class"] | None = Field(None, description="product 按产品、class 按存货分类，缺省 product")
    class_grade: StrictInt | None = Field(None, ge=1, le=9, description="by=class 时往上取的分类级次，1 到 9，缺省 2")
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="存货编码，" + _CODES)
    inv_class: CodePrefix | None = Field(None, description=_CLASS)
    include_unverified: StrictBool | None = Field(None, description="为 true 时连未审核的入库单一起算。缺省只含已审核")
    limit: StrictInt | None = Field(None, ge=1, le=5000, description="最多返回的行数，1 到 5000，缺省 1000")


class MoProgressIn(_Range):
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="产品存货编码，" + _CODES)
    inv_class: CodePrefix | None = Field(None, description="产品所属" + _CLASS)
    open_only: StrictBool | None = Field(None, description="为 true 时仅返回未关闭的订单行（含未审核的计划行），缺省返回全部")
    limit: StrictInt | None = Field(None, ge=1, le=2000, description="最多返回的订单行数，1 到 2000，缺省 500")


class MoConsumptionIn(_Range):
    parent: list[Word] | None = Field(None, min_length=1, max_length=20, description="母件（产品）存货编码，" + _CODES)
    inv_class: CodePrefix | None = Field(None, description="母件所属" + _CLASS)
    limit: StrictInt | None = Field(None, ge=1, le=2000, description="最多返回的（母件，子件）行，1 到 2000，缺省 500")


class _Items(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    count: Scalar = Field(None, description="返回的行数")
    truncated: Scalar = Field(None, description=_TRUNCATED)


class ProductionDailyOut(_Items):
    days: Scalar = Field(None, description="区间内有入库的日期个数（同样的过滤条件，不受 limit 影响）")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="汇总行：date、inv_code、inv_name、unit（by=product）或 class_code、class_name（by=class）、"
        "qty、docs（入库单张数）。" + _QTY,
    )


class MoProgressOut(_Items):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="订单行：mo_code、mo_line、日期、产品、dept_name、qty（订单数量）、qualified_in（合格入库累计）、"
        "status。" + _QTY,
    )


class MoConsumptionOut(_Items):
    items: list[dict[str, Any]] | None = Field(
        None,
        description="（母件，子件）行：parent_*、mo_count、mo_qty、qualified_in、comp_*、bom_qty（标准用量）、"
        "issued_qty（已领数量）。母件数量在各子件行上重复。" + _QTY,
    )


PRODUCTION_DAILY_SUMMARY = "统计产成品入库"
PRODUCTION_DAILY_DOC = op_doc(
    "按日或月、按产品或存货分类汇总产成品入库的数量和入库单张数；缺省只含已审核入库单，超过 limit 时截断。"
)

MO_PROGRESS_SUMMARY = "查询订单完工状况"
MO_PROGRESS_DOC = op_doc("按订单行列出生产订单的数量、合格入库数量和状态；超过 limit 时截断。")

MO_CONSUMPTION_SUMMARY = "分析订单用料"
MO_CONSUMPTION_DOC = op_doc("按母件和子件列出区间内已审核生产订单的标准用量和已领数量；超过 limit 时截断。")


class MoLinesIn(CoAuth):
    date_field: Literal["create", "start"] | None = Field(
        None, description="日期区间依据字段：create 制单日期（缺省）、start 开工日期"
    )
    date_from: str = Field(..., pattern=DATE, description="起始日期 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省为 date；最多 366 天")
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="产品存货编码，" + _CODES)
    mo_code: Word | None = Field(None, description="生产订单号")
    dept: Word | None = Field(None, description="生产部门编码")
    wh: Word | None = Field(None, description="预入仓库编码")
    mo_class: Literal["standard", "nonstandard"] | None = Field(
        None, description="订单类别：standard 标准、nonstandard 非标准。缺省全部"
    )
    status: list[Literal["planned", "open", "closed"]] | None = Field(
        None,
        min_length=1,
        max_length=3,
        description="订单行状态：planned 未审核的计划、open 已审核生产中、closed 已关闭。缺省全部",
    )
    include_issued: StrictBool | None = Field(None, description="为 true 时另给每行子件已领数量合计 issued_qty")
    after: After | None = Field(None, description="上一页响应的 next，原样传回；翻页时其他条件保持不变")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页订单行数，1 到 1000，缺省 200")

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _span(self) -> MoLinesIn:
        _check_span(self.date_from, self.date_to)
        return self


class MoLinesOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    date_field: Scalar = Field(None, description="实际使用的日期口径")
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="订单行：mo_code、mo_line、mo_class、日期、产品、部门、仓库、qty、qualified_in、declared_qty、status；"
        "include_issued 时另有 issued_qty。" + _QTY,
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")


MO_LINES_SUMMARY = "查询生产订单明细"
MO_LINES_DOC = op_doc("按订单行列出生产订单的产品、部门、仓库、数量、日期和状态，可翻页；日期区间最多 366 天。")


class MoAllocationsIn(CoAuth):
    date_field: Literal["demand", "create", "start"] | None = Field(
        None, description="日期区间与排序依据字段：demand 子件需求日期（缺省）、create 制单日期、start 开工日期"
    )
    date_from: str | None = Field(None, pattern=DATE, description="起始日期 yyyy-MM-dd（含），缺省不限")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省不限")
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="产品存货编码，" + _CODES)
    comp: list[Word] | None = Field(None, min_length=1, max_length=20, description="子件存货编码，" + _CODES)
    mo_code: Word | None = Field(None, description="生产订单号")
    dept: Word | None = Field(None, description="生产部门编码")
    wh: Word | None = Field(None, description="子件领料仓库编码")
    mo_class: Literal["standard", "nonstandard"] | None = Field(None, description="订单类别：标准、非标准")
    status: list[Literal["planned", "open", "closed"]] | None = Field(
        None, min_length=1, max_length=3, description="订单行状态，取值同 mo_lines。缺省全部"
    )
    only_open: StrictBool | None = Field(None, description="为 true 时仅返回订单行未关闭且子件未领完的行")
    include_stock: StrictBool | None = Field(
        None, description="为 true 时另给现存量、在途和缺料；要有库存展望的查询权限"
    )
    only_short: StrictBool | None = Field(None, description="为 true 时仅返回缺料行，须与 include_stock 同时使用")
    stock_wh: list[Word] | None = Field(
        None, min_length=1, max_length=20, description="现存量、在途、占用仅统计指定仓库，须与 include_stock 同时使用"
    )
    after: After | None = Field(None, description="上一页响应的 next，原样传回；翻页时其他条件保持不变")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页子件行数，1 到 1000，缺省 200")

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _together(self) -> MoAllocationsIn:
        if self.date_from and self.date_to and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        if not self.include_stock and (self.only_short or self.stock_wh):
            raise ValueError("only_short、stock_wh 须与 include_stock 同时使用")
        return self


class MoAllocationsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    date_field: Scalar = Field(None, description="实际使用的日期口径")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="子件行：订单号、行号、类别、产品、部门、子件、仓库、demand_date、required、issued、remaining、"
        "has_substitutes、状态；include_stock 时另有 on_hand、on_the_way、other_demand、mo_demand、shortage。" + _QTY,
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")


class PlanItem(BaseModel):
    model_config = ConfigDict(extra="forbid")
    inv: Word = Field(..., description="产品存货编码")
    qty: StrictInt | StrictFloat = Field(..., gt=0, le=10**12, description="计划数量，大于 0，最多 6 位小数")

    @field_validator("qty")
    @classmethod
    def _qty(cls, value: int | float) -> int | float:
        check_qty(value, "qty")
        return value


class MaterialCheckIn(CoAuth):
    items: list[PlanItem] = Field(..., min_length=1, max_length=50, description="拟生产的产品和数量，1 到 50 项")
    levels: StrictInt | None = Field(None, ge=1, le=10, description="物料清单展开层数，1 到 10，缺省 1（单层）")
    as_of: str | None = Field(None, pattern=DATE, description="物料清单版本和子件的生效日期，缺省为 date")
    date_to: str | None = Field(None, pattern=DATE, description="在途与已有占用的统计截止日期（含），缺省为 date")
    stock_wh: list[Word] | None = Field(
        None, min_length=1, max_length=20, description="现存量、在途、占用只取这些仓库"
    )

    @field_validator("as_of", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        return _real_date(value)


class MaterialCheckOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    as_of: Scalar = Field(None, description="实际用的物料清单日期")
    date_to: Scalar = Field(None, description="实际用的供需截止日期")
    levels: Scalar = Field(None, description="展开层数")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="子件合计：comp_code、comp_name、comp_std、unit、level、expanded、required、on_hand、on_the_way、"
        "demand、available、shortage。" + _QTY,
    )
    no_bom: list[str] | None = Field(None, description="在 as_of 没有已审核主物料清单的产品编码")
    truncated: Scalar = Field(None, description="有产品展开的子件行超过上限时为 true")


MO_ALLOCATIONS_SUMMARY = "查询订单子件明细"
MO_ALLOCATIONS_DOC = op_doc("按子件行列出生产订单的应领、已领、未领数量和需求日期，可带现存量、在途和缺料，可翻页。")

MATERIAL_CHECK_SUMMARY = "检查用料缺口"
MATERIAL_CHECK_DOC = op_doc("按物料清单展开一组产品和数量，逐个子件对比现存量、在途和已有占用，给出缺料数量。")
