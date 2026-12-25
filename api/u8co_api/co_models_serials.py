"""库存单据明细行上的序列号 serials：字符串数组，个数等于该行主计量数量（红字按绝对值）。

新增收采购入库、产成品入库、其他入库、其他出库、销售出库、调拨单、材料出库；生单（含 sources）收采购入库、产成品入库、材料出库、
销售出库、调拨单，红字同样收；修改收以上七种单据，行上给保存后的全部序列号，空数组为清空，没带为不改。
这里只查形状和个数；账套是否启用序列号管理、存货是否序列号管理、出库的序列号是否在库由桥查（与桥 StockSnReq 一致）。
"""

from __future__ import annotations

import unicodedata
from decimal import Decimal, InvalidOperation

from u8co_api.errors import FieldValueError

SERIALS_KEY = "serials"
# 霰弹豁免：新增可带序列号的库存单据类型，API 与客户端分包发布各存一份。
SERIAL_CREATE_TYPES = ("purchase_in", "product_in", "other_in", "other_out", "sale_out", "transfer", "material_out")
# 生单行可带 serials 的目标类型。
SERIAL_GENERATE_TYPES = ("purchase_in", "product_in", "material_out", "sale_out", "transfer")
# 修改的行可带 serials 的类型。
SERIAL_UPDATE_TYPES = tuple(dict.fromkeys(SERIAL_CREATE_TYPES + SERIAL_GENERATE_TYPES))
SN_MAX = 60
QTY_MAX = 100000  # 一行序列号个数上限；超过的数量不展开比对，直接按不合法拒绝


def _key(row: dict) -> str | None:
    return next((key for key in row if key.lower() == SERIALS_KEY), None)


def _qty(name: str, row: dict) -> Decimal | None:
    raw = next((value for key, value in row.items() if key.lower() == name), None)
    if isinstance(raw, bool) or not isinstance(raw, (int, float, str)):
        return None
    try:
        parsed = Decimal(str(raw).strip())
    except InvalidOperation:
        return None
    return parsed.copy_abs() if parsed.is_finite() else None  # NaN、sNaN、Infinity 按不合法处理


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


def _check_row(qty_name: str, row: dict, value: object, field: str) -> list[str]:
    items = _items(value, field)
    qty = _qty(qty_name, row)
    if qty is None or qty <= 0 or qty > QTY_MAX or qty != qty.to_integral_value():
        raise FieldValueError(field, f"填 serials 的行数量必须是 1 到 {QTY_MAX} 的整数")
    if int(qty) != len(items):
        raise FieldValueError(field, f"序列号个数 {len(items)} 与数量 {int(qty)} 不一致")
    _unique("", items, field, set())
    return items


def _unique(inv: str, items: list[str], field: str, seen: set[str]) -> None:
    for text in items:
        mark = inv + "\x01" + text.lower()
        if mark in seen:
            raise FieldValueError(field, "序列号重复：" + text)
        seen.add(mark)


def without_serials(kind: str, lines: list[dict] | None) -> list[dict]:
    """新增：校验各行的 serials，返回去掉 serials 的行副本（其余字段交给 nested_lines 等照常检查）。"""
    seen: set[str] = set()
    rest = []
    for index, row in enumerate(lines or []):
        key = _key(row)
        if key is None:
            rest.append(row)
            continue
        field = f"lines.{index}.{SERIALS_KEY}"
        if kind not in SERIAL_CREATE_TYPES:
            raise FieldValueError(field, "该单据类型新增时不能填 serials")
        items = _check_row("itvquantity" if kind == "transfer" else "iquantity", row, row[key], field)
        inv = str(next((v for k, v in row.items() if k.lower() == "cinvcode"), "")).strip().lower()
        _unique(inv, items, field, seen)
        rest.append({k: v for k, v in row.items() if k != key})
    return rest


def check_gen_serials(kind: str, lines: list[dict] | None, at: str = "lines") -> None:
    """生单：校验各行的 serials；各行之间同一存货的重复由桥查（请求里没有存货）。at 是行数组的路径。"""
    for index, row in enumerate(lines or []):
        key = _key(row)
        if key is None:
            continue
        field = f"{at}.{index}.{SERIALS_KEY}"
        if kind not in SERIAL_GENERATE_TYPES:
            raise FieldValueError(field, "该单据类型生单时不能填 serials")
        _check_row("quantity", row, row[key], field)


def _low(row: dict, name: str) -> object:
    return next((value for key, value in row.items() if key.lower() == name), None)


def _update_row(kind: str, row: dict, value: object, field: str) -> None:
    op = str(_low(row, "op") or "").strip().lower()
    if kind not in SERIAL_UPDATE_TYPES:
        raise FieldValueError(field, "该单据类型修改时不能填 serials")
    if op == "delete":
        raise FieldValueError(field, "删除的行不能填 serials")
    if value == []:
        return
    qty_name = "itvquantity" if kind == "transfer" else "iquantity"
    if op == "add" or _low(row, qty_name) is not None:
        _check_row(qty_name, row, value, field)
    else:
        _unique("", _items(value, field), field, set())


def check_update_serials(kind: str, lines: list[dict] | None) -> None:
    """修改：没送数量的行由桥按保存后的数量核对个数；与没改的行重复也由桥查。"""
    for index, row in enumerate(lines or []):
        key = _key(row)
        if key is not None:
            _update_row(kind, row, row[key], f"lines.{index}.{SERIALS_KEY}")
