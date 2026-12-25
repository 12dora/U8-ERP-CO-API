"""vouchers/create 明细行上的序列号 serials（库存单据）：字符串数组，个数等于该行主计量数量。

只有新增这六类收：采购入库（蓝字）、其他入库、其他出库、销售出库、调拨单、材料出库（蓝字）。修改、生单的行不收（值不能嵌套）。
这里只查形状和个数；账套是否启用序列号管理、存货是否序列号管理、出库的序列号是否在库由桥查（与桥 StockSnReq 一致）。
"""

from __future__ import annotations

import unicodedata
from decimal import Decimal, InvalidOperation

from u8co_api.errors import FieldValueError

SERIALS_KEY = "serials"
# 霰弹豁免：新增可带序列号的库存单据类型，API 与客户端分包发布各存一份。
SERIAL_CREATE_TYPES = ("purchase_in", "other_in", "other_out", "sale_out", "transfer", "material_out")
# 红字（表头 red=true）不收 serials 的类型。
_RED_REFUSED = {"purchase_in": "红字采购入库单", "material_out": "红字材料出库单"}
SN_MAX = 60
QTY_MAX = 100000  # 一行序列号个数上限；超过的数量不展开比对，直接按不合法拒绝


def _key(row: dict) -> str | None:
    return next((key for key in row if key.lower() == SERIALS_KEY), None)


def _qty(kind: str, row: dict) -> Decimal | None:
    name = "itvquantity" if kind == "transfer" else "iquantity"
    raw = next((value for key, value in row.items() if key.lower() == name), None)
    if isinstance(raw, bool) or not isinstance(raw, (int, float, str)):
        return None
    try:
        parsed = Decimal(str(raw).strip())
    except InvalidOperation:
        return None
    return parsed if parsed.is_finite() else None  # NaN、sNaN、Infinity 按不合法处理


def _items(value: object, field: str) -> list[str]:
    if not isinstance(value, list) or not value:
        raise FieldValueError(field, "serials 必须是非空的字符串数组")
    out = []
    for item in value:
        text = item.strip() if isinstance(item, str) else ""
        if not 1 <= len(text) <= SN_MAX:
            raise FieldValueError(field, f"序列号必须是 1 到 {SN_MAX} 个字符的字符串")
        if any(_is_control(char) for char in text):
            raise FieldValueError(field, "序列号含控制字符：" + repr(text))
        out.append(text)
    return out


def _is_control(char: str) -> bool:
    # 与 co_models_mo 一致：拒 Unicode 类别 C*（控制、格式、代理、私用、未分配）；普通空格照收。
    return char != " " and unicodedata.category(char)[0] == "C"


def _red(head: dict | None) -> bool:
    return any(key.lower() == "red" and value is True for key, value in (head or {}).items())


def _check_row(kind: str, row: dict, value: object, field: str, seen: set[str]) -> None:
    if kind not in SERIAL_CREATE_TYPES:
        raise FieldValueError(field, "该单据类型新增时不能填 serials")
    items = _items(value, field)
    qty = _qty(kind, row)
    if qty is None or qty <= 0 or qty > QTY_MAX or qty != qty.to_integral_value():
        raise FieldValueError(field, f"填 serials 的行数量必须是 1 到 {QTY_MAX} 的整数")
    if int(qty) != len(items):
        raise FieldValueError(field, f"序列号个数 {len(items)} 与数量 {int(qty)} 不一致")
    inv = str(next((v for k, v in row.items() if k.lower() == "cinvcode"), "")).strip().lower()
    for text in items:
        mark = inv + "\x01" + text.lower()
        if mark in seen:
            raise FieldValueError(field, "序列号重复：" + text)
        seen.add(mark)


def without_serials(kind: str, lines: list[dict] | None, head: dict | None = None) -> list[dict]:
    """校验各行的 serials，返回去掉 serials 的行副本（其余字段交给 nested_lines 等照常检查）。"""
    seen: set[str] = set()
    rest = []
    for index, row in enumerate(lines or []):
        key = _key(row)
        if key is None:
            rest.append(row)
            continue
        field = f"lines.{index}.serials"
        if kind in _RED_REFUSED and _red(head):
            raise FieldValueError(field, _RED_REFUSED[kind] + "不能填 serials")
        _check_row(kind, row, row[key], field, seen)
        rest.append({k: v for k, v in row.items() if k != key})
    return rest
