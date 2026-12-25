"""采购类报表 /v1/co/reports/purchase_price_history、inspection_pending、unbilled_receipts、purchase_receipts_daily
的请求和响应。字段名与桥一致，响应放行桥多给的字段。

金额是数字（本币，两位小数），数量是数字（六位小数），单价是数字（六位小数）。inspection_pending、unbilled_receipts
按单据日期升序翻页（after / next）；价格历史和入库日报用 limit 截断。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import _AFTER, _NEXT, After, Word, _real_date

_VENDOR = "供应商编码，1 到 20 个，每个 1 到 60 个字符"
_INV = "存货编码，1 到 20 个，每个 1 到 60 个字符"
_WH = "仓库编码，1 到 20 个，每个 1 到 60 个字符"
_UNVERIFIED = "为 true 时连未审核的单据一起算。缺省只含已审核的"

PRICE_HISTORY_SUMMARY = "查询采购价格历史"
PRICE_HISTORY_DOC = op_doc(
    "按采购订单、入库单或发票的表体行列出数量、金额和折算单价，新的在前，另给每个存货、供应商最近一次价格。"
    "inv、vendor 至少给一个。"
)

INSPECTION_PENDING_SUMMARY = "查询待检队列"
INSPECTION_PENDING_DOC = op_doc(
    "来料或产品检验的待办：待报检的来源行、待检验的报检单行、待入库的检验单，按单据日期从早到晚翻页。"
)

UNBILLED_RECEIPTS_SUMMARY = "查询未开票采购入库"
UNBILLED_RECEIPTS_DOC = op_doc("列出未开票或未结算完的采购入库单行和估价合计，按入库日期从早到晚翻页。")

RECEIPTS_DAILY_SUMMARY = "统计采购入库"
RECEIPTS_DAILY_DOC = op_doc("按日或按月，按物料、供应商或仓库汇总采购入库数量和无税金额，超过 limit 时截断。")


class _Filtered(CoAuth):
    vendor: list[Word] | None = Field(None, min_length=1, max_length=20, description=_VENDOR)
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description=_INV)
    date_from: str | None = Field(None, pattern=DATE, description="单据日期起 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="单据日期止 yyyy-MM-dd（含）")

    @field_validator("date_from", "date_to")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _range(self) -> _Filtered:
        if self.date_from is not None and self.date_to is not None and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        return self


class PurchasePriceHistoryIn(_Filtered):
    source: Literal["order", "receipt", "invoice"] | None = Field(
        None, description="取价单据：order 采购订单、receipt 采购入库单、invoice 采购发票（缺省）"
    )
    date_from: str = Field(..., pattern=DATE, description="单据日期起 yyyy-MM-dd（含）")
    include_unverified: StrictBool | None = Field(None, description=_UNVERIFIED)
    limit: StrictInt | None = Field(None, ge=1, le=2000, description="items、last 各自的最多行数，1 到 2000，缺省 500")

    @model_validator(mode="after")
    def _need_one(self) -> PurchasePriceHistoryIn:
        if self.inv is None and self.vendor is None:
            raise ValueError("inv 和 vendor 至少要给一个")
        return self


class InspectionPendingIn(_Filtered):
    kind: Literal["incoming", "product"] | None = Field(None, description="incoming 来料（缺省）、product 产品")
    stage: Literal["declare", "check", "receipt"] | None = Field(
        None, description="declare 待报检（缺省）、check 待检验、receipt 待入库"
    )
    after: After | None = Field(None, description=_AFTER)
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页行数，1 到 1000，缺省 200")

    @model_validator(mode="after")
    def _no_vendor(self) -> InspectionPendingIn:
        if self.kind == "product" and self.vendor is not None:
            raise ValueError("产品检验没有供应商，不能按 vendor 过滤")
        return self


class UnbilledReceiptsIn(_Filtered):
    basis: Literal["invoice", "settle"] | None = Field(
        None, description="口径：invoice 按已开票数量（缺省）、settle 按已结算数量"
    )
    include_opening: StrictBool | None = Field(None, description="为 true（缺省）时含采购期初入库单")
    wh: list[Word] | None = Field(None, min_length=1, max_length=20, description=_WH)
    after: After | None = Field(None, description=_AFTER)
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页行数，1 到 1000，缺省 200")


class PurchaseReceiptsDailyIn(_Filtered):
    date_from: str = Field(..., pattern=DATE, description="入库日期起 yyyy-MM-dd（含）")
    group_by: Literal["day", "month"] | None = Field(None, description="day 按日（缺省）、month 按月")
    by: Literal["material", "vendor", "warehouse"] | None = Field(
        None, description="汇总对象：material 物料（缺省）、vendor 供应商、warehouse 仓库"
    )
    wh: list[Word] | None = Field(None, min_length=1, max_length=20, description=_WH)
    include_unverified: StrictBool | None = Field(None, description=_UNVERIFIED)
    limit: StrictInt | None = Field(None, ge=1, le=5000, description="返回的最多行数，1 到 5000，缺省 1000")


class _Out(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")


class PurchasePriceHistoryOut(_Out):
    source: Scalar = Field(None, description="取价单据")
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期")
    count: Scalar = Field(None, description="items 的行数")
    truncated: Scalar = Field(None, description="items 是否因 limit 而不全")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="单据行：date、id、line_id、code、vendor_code、vendor_name、inv_code、inv_name、unit、qty、amount、"
        "amount_tax、unit_price、unit_price_tax、currency。金额本币",
    )
    last: list[dict[str, Any]] | None = Field(None, description="每个存货、供应商最近一次价格，字段同 items")
    last_truncated: Scalar = Field(None, description="last 是否因 limit 而不全")


class InspectionPendingOut(_Out):
    kind: Scalar = Field(None, description="incoming 或 product")
    stage: Scalar = Field(None, description="队列阶段")
    as_of: Scalar = Field(None, description="计算等待天数的日期（登录日期）")
    total: Scalar = Field(None, description="本阶段符合条件的总行数")
    next: Scalar = Field(None, description=_NEXT)
    items: list[dict[str, Any]] | None = Field(
        None,
        description="待办行：id、line_id、code、date、vendor_code、vendor_name、inv_code、inv_name、unit、wh_code、qty、"
        "done_qty、pending_qty、verified、days",
    )


class UnbilledReceiptsOut(_Out):
    basis: Scalar = Field(None, description="invoice 或 settle")
    date_from: Scalar = Field(None, description="起始日期；没给时为 null")
    date_to: Scalar = Field(None, description="截止日期")
    next: Scalar = Field(None, description=_NEXT)
    items: list[dict[str, Any]] | None = Field(
        None,
        description="入库单行：id、line_id、code、date、vendor_code、vendor_name、wh_code、wh_name、inv_code、inv_name、"
        "unit、qty、billed_qty、settled_qty、residual_qty、est_amount、days、opening",
    )
    totals: dict[str, Any] | None = Field(None, description="全部符合条件行的 lines、est_amount")


class PurchaseReceiptsDailyOut(_Out):
    date_from: Scalar = Field(None, description="起始日期")
    date_to: Scalar = Field(None, description="截止日期")
    group_by: Scalar = Field(None, description="day 或 month")
    by: Scalar = Field(None, description="汇总对象")
    count: Scalar = Field(None, description="返回的行数")
    truncated: Scalar = Field(None, description="是否因 limit 而没有返回全部行")
    days: Scalar = Field(None, description="窗口内有入库的日期个数")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="汇总行：date、分组键（物料、供应商或仓库）、qty（按供应商、仓库时为 null）、amount、docs",
    )
