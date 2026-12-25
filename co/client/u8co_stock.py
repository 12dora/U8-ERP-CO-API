"""货位流水 stock/position_moves 的查询条件和正文。是不是库存单据类型由桥判断。"""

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


class U8CoStockMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def stock_position_moves(self, call: U8Call, query: StockMovesQuery) -> dict[str, Any]:
        return self.call("/v1/stock/position_moves", _moves_fields(call, query))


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
