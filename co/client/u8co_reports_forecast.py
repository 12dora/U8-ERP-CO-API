"""库存展望 /v1/reports/stock_forecast 和销售毛利分析 /v1/reports/sales_margin 的查询条件和正文。混入 U8CoClient。

字段和取值范围与桥一致；桥还会再查一遍。库存展望的 after 是桥给的不透明游标，原样传回；销售毛利分析不翻页。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common, _limit, _put_optional, _text, _ymd
from co.client.u8co_reports import _code_prefix, _put_flag

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

STOCK_FORECAST_ROUTE = "/v1/reports/stock_forecast"
SALES_MARGIN_ROUTE = "/v1/reports/sales_margin"
MARGIN_DIMS = ("customer", "inventory", "department", "person")


@dataclass(frozen=True)
class StockForecastQuery:
    """库存展望。date_to 空时桥取 date；by_wh、nonzero 缺省 true，include_frozen、timeline 缺省 false（不发送）。
    timeline 为 true 时 limit 最多 100（桥缺省 50）。"""

    inv: tuple[str, ...] | None = None
    wh: tuple[str, ...] | None = None
    inv_class: str = ""
    date_to: str = ""
    by_wh: bool | None = None
    nonzero: bool | None = None
    include_frozen: bool | None = None
    timeline: bool | None = None
    after: str = ""
    limit: int | None = None


@dataclass(frozen=True)
class SalesMarginQuery:
    """销售毛利分析。group_by 为 None 时桥按客户分组，空元组只出合计；date_to 空时桥取 date。"""

    date_from: str
    date_to: str = ""
    group_by: tuple[str, ...] | None = None
    customer: tuple[str, ...] | None = None
    inv: tuple[str, ...] | None = None
    inv_class: str = ""
    department: tuple[str, ...] | None = None
    person: tuple[str, ...] | None = None
    include_unverified: bool | None = None
    limit: int | None = None


class U8CoForecastMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def report_stock_forecast(self, call: U8Call, query: StockForecastQuery) -> dict[str, Any]:
        return self.call(STOCK_FORECAST_ROUTE, stock_forecast_fields(call, query))

    def report_sales_margin(self, call: U8Call, query: SalesMarginQuery) -> dict[str, Any]:
        return self.call(SALES_MARGIN_ROUTE, sales_margin_fields(call, query))


def _codes(fields: dict[str, Any], key: str, values: object) -> None:
    if values is None:
        return
    if not isinstance(values, (list, tuple)) or not 1 <= len(values) <= 20:
        raise ValueError(f"{key} 必须是 1 到 20 个编码")
    fields[key] = [_text(code, f"{key} 编码", 60) for code in values]


def stock_forecast_fields(call: U8Call, query: StockForecastQuery) -> dict[str, Any]:
    if query.timeline and query.limit is not None and query.limit > 100:
        raise ValueError("timeline 为 true 时 limit 最多 100")
    fields = _common(call)
    _codes(fields, "inv", query.inv)
    _codes(fields, "wh", query.wh)
    _put_optional(fields, "inv_class", query.inv_class and _code_prefix(query.inv_class, "inv_class"))
    _put_optional(fields, "date_to", query.date_to and _ymd(query.date_to, "date_to"))
    for key in ("by_wh", "nonzero", "include_frozen", "timeline"):
        _put_flag(fields, key, getattr(query, key))
    _put_optional(fields, "after", query.after and _text(query.after, "after", 512))
    _put_optional(fields, "limit", _limit(query.limit, 1000))
    return fields


def _group_by(values: object) -> list[str] | None:
    if values is None:
        return None
    message = "group_by 只能是 " + "、".join(MARGIN_DIMS) + " 中不重复的若干项"
    if not isinstance(values, (list, tuple)) or len(set(values)) != len(values):
        raise ValueError(message)
    if any(item not in MARGIN_DIMS for item in values):
        raise ValueError(message)
    return list(values)


def sales_margin_fields(call: U8Call, query: SalesMarginQuery) -> dict[str, Any]:
    if query.date_to and query.date_from > query.date_to:
        raise ValueError("date_from 不能晚于 date_to")
    fields = _common(call)
    fields["date_from"] = _ymd(query.date_from, "date_from")
    _put_optional(fields, "date_to", query.date_to and _ymd(query.date_to, "date_to"))
    dims = _group_by(query.group_by)
    if dims is not None:
        fields["group_by"] = dims
    _codes(fields, "customer", query.customer)
    _codes(fields, "inv", query.inv)
    _put_optional(fields, "inv_class", query.inv_class and _code_prefix(query.inv_class, "inv_class"))
    _codes(fields, "department", query.department)
    _codes(fields, "person", query.person)
    _put_flag(fields, "include_unverified", query.include_unverified)
    _put_optional(fields, "limit", _limit(query.limit, 1000))
    return fields
