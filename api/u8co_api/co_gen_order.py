"""采购订单参照请购单（purchase_requisition）的表头表体校验。与桥 PuAppGen.CheckRequest 一致，其余字段由桥按白名单校验。"""

from __future__ import annotations

from collections.abc import Callable
from typing import TYPE_CHECKING

from u8co_api.co_models_gen_row import check_at
from u8co_api.errors import FieldValueError

if TYPE_CHECKING:
    from u8co_api.co_gen_sources import CoGenSource

ORDER_KIND = "purchase_order"
# 这些取请购单行，不能由调用方改。
_FROM_REQUISITION = frozenset({"cinvcode", "iquantity", *(f"cfree{n}" for n in range(1, 11))})


def _check_head(head: dict | None) -> None:
    for key, value in (head or {}).items():
        if key.lower() == "cvencode" and value is not None and str(value).strip():
            return
    raise FieldValueError("head.cvencode", "必须填写供应商")


def _check_row(row: dict, at: str) -> None:
    for key in row:
        if key.lower() in _FROM_REQUISITION:
            raise FieldValueError(f"{at}.{key}", "不能设置字段 " + key)


def check_order_gen(head: dict | None, lines: list[dict]) -> None:
    """单张请购单（id + lines）。"""
    _check_head(head)
    for at, row in enumerate(lines):
        _check_row(row, f"lines.{at}")


def check_order_sources(
    _source: str, head: dict | None, sources: list[CoGenSource], row_check: Callable[[dict, set[int]], None]
) -> None:
    """多张请购单（sources）。"""
    _check_head(head)
    seen: set[int] = set()
    for s_idx, one in enumerate(sources):
        for l_idx, row in enumerate(one.lines):
            at = f"sources.{s_idx}.lines.{l_idx}"
            check_at(at, lambda one_row: row_check(one_row, seen), row)
            _check_row(row, at)
