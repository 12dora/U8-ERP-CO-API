"""库存展望 /v1/co/reports/stock_forecast 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

数量是数字（六位小数）。按（存货，仓库）翻页（after / next）；合计覆盖全部符合条件的行。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import After, CodePrefix, Word, _real_date

STOCK_FORECAST_SUMMARY = "库存展望"

STOCK_FORECAST_DOC = op_doc(
    "按存货（缺省再按仓库）给出现存量、截止日期的预计入库和预计出库，并算出可用量。按存货、仓库翻页，timeline 为 true 时另带按日期的预计收发。"
)

_CODES = "1 到 20 个编码，缺省不限"


class StockForecastIn(CoAuth):
    inv: list[Word] | None = Field(None, min_length=1, max_length=20, description="存货编码。" + _CODES)
    wh: list[Word] | None = Field(None, min_length=1, max_length=20, description="仓库编码。" + _CODES)
    inv_class: CodePrefix | None = Field(None, description="存货分类编码前缀（含下级），1 到 40 位数字、字母、点或短横")
    date_to: str | None = Field(None, pattern=DATE, description="截止日期 yyyy-MM-dd（含），缺省为登录日期（date）")
    by_wh: StrictBool | None = Field(None, description="缺省 true：按存货 + 仓库分行；false 时每个存货一行")
    nonzero: StrictBool | None = Field(None, description="缺省 true：去掉现存量、预计入库、预计出库都为 0 的行")
    include_frozen: StrictBool | None = Field(None, description="为 true 时现存量取整表数量，不扣冻结。缺省 false")
    timeline: StrictBool | None = Field(None, description="为 true 时每行另带按日期排列的预计收发（events）。缺省 false")
    after: After | None = Field(None, description="上一页响应的 next，原样传回")
    limit: StrictInt | None = Field(None, ge=1, le=1000, description="每页行数，1 到 1000，缺省 200；timeline 为 true 时最多 100、缺省 50")

    @field_validator("date_to")
    @classmethod
    def _real(cls, value: str | None) -> str | None:
        return _real_date(value)

    @model_validator(mode="after")
    def _timeline_limit(self) -> StockForecastIn:
        if self.timeline and self.limit is not None and self.limit > 100:
            raise ValueError("timeline 为 true 时 limit 最多 100")
        return self


class StockForecastOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    date_to: Scalar = Field(None, description="实际用的截止日期")
    by_wh: Scalar = Field(None, description="是否按仓库分行")
    include_frozen: Scalar = Field(None, description="现存量是否含冻结")
    sale_order_checked: Scalar = Field(None, description="销售订单是否只算已审核（库存选项 bCheckSaleOrderForKcView「是否包含未审核销售订单」为假；为真时连未审核的也算，此处为 false）")
    mo_state_checked: Scalar = Field(None, description="生产订单是否只算已审核（库存选项 bCheckMoOrderStateForKcView「库存展望是否检查生产订单状态」为真；为假时只排除已关闭的）")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="inv_code、inv_name、inv_std、inv_class、unit、wh_code（没有仓库的预计收发为 null；by_wh=false 时为 null）、wh_name、"
        "on_hand、in_po、in_arrival、in_mo、in_total、out_so、out_dispatch、out_mo_alloc、out_total、available；"
        "timeline 时另有 events：date、kind、qty_in、qty_out、balance。数量为数字（六位小数）",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页为 null")
    totals: dict[str, Any] | None = Field(None, description="全部符合条件的行的合计：rows、on_hand、in_total、out_total、available")
