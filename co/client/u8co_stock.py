"""货位流水 stock/position_moves、序列号 stock/serials 和 stock/serial_history 的查询条件和正文。
是不是库存单据类型由桥判断。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _after, _common, _int, _limit, _put_optional, _text, _ufts, _ymd
from co.client.u8co_kinds import KIND_NAMES
from co.client.u8co_reports import _position_prefix

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call


@dataclass(frozen=True)
class StockMovesQuery:
    wh: str = ""
    # 货位编码前缀，含下级货位。
    position: str = ""
    inv: str = ""
    batch: str = ""
    doc_type: str = ""
    doc_id: int | None = None
    date_from: str = ""
    date_to: str = ""
    changed_since: str = ""
    after: int | None = None
    limit: int | None = None


@dataclass(frozen=True)
class StockSerialsQuery:
    sn: str = ""
    sn_prefix: str = ""
    inv: str = ""
    wh: str = ""
    # 货位编码前缀，含下级货位。
    position: str = ""
    batch: str = ""
    # U8 序列号状态 0 到 15。
    state: int | None = None
    after: int | None = None
    limit: int | None = None


@dataclass(frozen=True)
class StockSerialHistoryQuery:
    sn: str
    inv: str = ""
    # 上一页响应的 next。
    after: str = ""
    limit: int | None = None


class U8CoStockMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def stock_position_moves(self, call: U8Call, query: StockMovesQuery) -> dict[str, Any]:
        return self.call("/v1/stock/position_moves", _moves_fields(call, query))

    def stock_serials(self, call: U8Call, query: StockSerialsQuery) -> dict[str, Any]:
        return self.call("/v1/stock/serials", _serials_fields(call, query))

    def stock_serial_history(self, call: U8Call, query: StockSerialHistoryQuery) -> dict[str, Any]:
        fields = _common(call)
        fields["sn"] = _text(query.sn, "sn", 60)
        _put_optional(fields, "inv", query.inv and _text(query.inv, "inv", 60))
        _put_optional(fields, "after", query.after and _text(query.after, "after", 60))
        _put_optional(fields, "limit", _limit(query.limit, 500))
        return self.call("/v1/stock/serial_history", fields)


def _serials_fields(call: U8Call, query: StockSerialsQuery) -> dict[str, Any]:
    if query.sn and query.sn_prefix:
        raise ValueError("sn 和 sn_prefix 只能给一个")
    fields = _common(call)
    for name in ("sn", "sn_prefix", "inv", "wh", "batch"):
        value = getattr(query, name)
        _put_optional(fields, name, value and _text(value, name, 60))
    _put_optional(fields, "position", query.position and _position_prefix(query.position))
    _put_optional(fields, "state", None if query.state is None else _int(query.state, "state", 0, 15))
    _put_optional(fields, "after", None if query.after is None else _after(query.after))
    _put_optional(fields, "limit", _limit(query.limit, 500))
    return fields


def _moves_fields(call: U8Call, query: StockMovesQuery) -> dict[str, Any]:
    fields = _common(call)
    _put_optional(fields, "wh", query.wh and _text(query.wh, "wh", 60))
    _put_optional(fields, "position", query.position and _position_prefix(query.position))
    _put_optional(fields, "inv", query.inv and _text(query.inv, "inv", 60))
    _put_optional(fields, "batch", query.batch and _text(query.batch, "batch", 60))
    _put_document(fields, query)
    _put_optional(fields, "date_from", query.date_from and _ymd(query.date_from, "date_from"))
    _put_optional(fields, "date_to", query.date_to and _ymd(query.date_to, "date_to"))
    if query.date_from and query.date_to and query.date_from > query.date_to:
        raise ValueError("date_from 不能晚于 date_to")
    _put_optional(fields, "changed_since", query.changed_since and _ufts(query.changed_since))
    _put_optional(fields, "after", None if query.after is None else _after(query.after))
    _put_optional(fields, "limit", _limit(query.limit, 500))
    return fields


def _put_document(fields: dict[str, Any], query: StockMovesQuery) -> None:
    if query.doc_type and query.doc_type not in KIND_NAMES:
        raise ValueError("doc_type 不是单据类型")
    if query.doc_id is not None and not query.doc_type:
        raise ValueError("doc_id 要和 doc_type 一起使用")
    _put_optional(fields, "doc_type", query.doc_type)
    _put_optional(fields, "doc_id", None if query.doc_id is None else _int(query.doc_id, "doc_id", 1, 2147483647))
