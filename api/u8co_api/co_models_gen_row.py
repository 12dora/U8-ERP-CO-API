"""参照生单明细行的公共校验：来源行 id 与数量（从 co_models_edit 移出，免得那个文件超长）。"""

from __future__ import annotations

import math
from collections.abc import Callable
from decimal import ROUND_HALF_UP, Decimal

from u8co_api.errors import FieldValueError

_ID_MAX = 2147483647
_QTY_MAX = 10**12
_QTY_QUANT = Decimal("0.000001")


def _source_id(row: dict, seen: set[int]) -> None:
    raw = row.get("source_line_id")
    if type(raw) is not int:
        raise RowValueError("source_line_id", "source_line_id 无效")
    if raw < 1 or raw > _ID_MAX:
        raise RowValueError("source_line_id", "source_line_id 无效")
    if raw in seen:
        raise RowValueError("source_line_id", "source_line_id 重复")
    seen.add(raw)


def _quantity(value: object, allow_negative: bool = False) -> None:
    if type(value) not in (int, float):
        raise RowValueError("quantity", "数量无效")
    # 大整数先比范围：float() 会 OverflowError（500）。
    if type(value) is int and abs(value) > _QTY_MAX:
        raise RowValueError("quantity", "数量无效")
    number = float(value)
    if not math.isfinite(number) or abs(number) > _QTY_MAX or number == 0:
        raise RowValueError("quantity", "数量无效")
    if not allow_negative and number < 0:
        raise RowValueError("quantity", "数量无效")
    if allow_negative and Decimal(str(value)).quantize(_QTY_QUANT, rounding=ROUND_HALF_UP) == 0:
        raise RowValueError("quantity", "数量无效")


class RowValueError(ValueError):
    """行内某个字段的错误：field 是该行里的字段名。多来源生单据此补全 sources.<i>.lines.<j> 路径（co_gen_purchase.check_rows）。"""

    def __init__(self, field: str, message: str) -> None:
        super().__init__(message)
        self.field = field


def check_at(path: str, check: Callable[[dict], None], row: dict) -> None:
    """校验一行；错误的 field 补成 <path>[.<字段>]。"""
    try:
        check(row)
    except ValueError as exc:
        name = getattr(exc, "field", "")
        raise FieldValueError(path + (f".{name}" if name else ""), str(exc)) from exc


def distinct_keys(row: dict) -> None:
    """字段名不分大小写：同一字段给两次时取哪个不确定，拒绝（与桥 FieldPath.RequireDistinct 一致）。"""
    seen: set[str] = set()
    for key in row:
        if key.lower() in seen:
            raise RowValueError(key.lower(), "字段重复 " + key)
        seen.add(key.lower())


def check_gen_row(row: dict, seen: set[int]) -> None:
    """source_line_id 是不重复的 1 到 2147483647 的整数，quantity 是大于 0、不超过 10^12 的有限数。"""
    distinct_keys(row)
    _source_id(row, seen)
    _quantity(row.get("quantity"))


def check_signed_gen_row(row: dict, seen: set[int]) -> None:
    """蓝字销售发票参照发货单（可混入已开票退货行）：quantity 是非 0、绝对值不超过 10^12 的有限数。"""
    distinct_keys(row)
    _source_id(row, seen)
    _quantity(row.get("quantity"), allow_negative=True)
