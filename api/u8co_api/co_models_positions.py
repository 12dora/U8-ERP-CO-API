"""入出库单明细行上的 positions（一行分到多个货位）：对象数组，键与 vouchers/load 返回的 positions 相同。

新增、修改、生单的行都收，代替单个货位 cposition。这里查形状、货位不重复、数量合计等于明细行数量；
货位是否属于仓库、是否末级、件数合计由桥查（与桥 StockPosReq 一致）。
"""

from __future__ import annotations

from decimal import Decimal, InvalidOperation

from u8co_api.co_models_gen_row import check_at, distinct_keys
from u8co_api.errors import FieldValueError

POSITIONS_KEY = "positions"
# 能指定货位的收发记录单据，与 position_clear 的类型相同。
# 霰弹豁免：API、客户端、桥分包发布，各存一份类型表。
POSITION_KINDS = ("purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out")
POSITIONS_MAX = 200
_CODE_MAX = 20
_QTY_MAX = 10**12
# 取自明细行的列：给了必须与明细行一致（由桥核对）。
_LINE_COLUMNS = frozenset(["cbatch", *(f"cfree{n}" for n in range(1, 11))])


def _find(row: dict, name: str) -> object:
    return next((value for key, value in row.items() if key.lower() == name), None)


def _number(value: object, field: str) -> Decimal:
    try:
        number = Decimal(str(value).strip()) if isinstance(value, (int, float, str)) and not isinstance(value, bool) else None
    except InvalidOperation:
        number = None
    if number is None or not number.is_finite() or not -_QTY_MAX <= number <= _QTY_MAX or number != round(number, 6):
        raise FieldValueError(field, "必须是数字，绝对值不超过 1000000000000，最多 6 位小数")
    return number


def _item(item: object, field: str) -> tuple[str, Decimal, bool]:
    """一条货位记录：返回（货位，数量，有没有件数）。"""
    if not isinstance(item, dict):
        raise FieldValueError(field, "positions 的每一项必须是对象")
    check_at(field, distinct_keys, item)
    code, qty, num = "", Decimal(0), False
    for key, value in item.items():
        low, at = key.lower(), f"{field}.{key}"
        if low == "cposcode":
            code = value.strip() if isinstance(value, str) else ""
        elif low == "iquantity":
            qty = _number(value, at)
        elif low == "inum":
            num = _number(value, at) is not None
        elif low not in _LINE_COLUMNS or not isinstance(value, str | None):
            raise FieldValueError(at, "positions 不能设置字段 " + key)
    if not 1 <= len(code) <= _CODE_MAX:
        raise FieldValueError(field + ".cposcode", f"货位 cposcode 必须是 1 到 {_CODE_MAX} 个字符的字符串")
    if qty == 0:
        raise FieldValueError(field + ".iquantity", "货位数量 iquantity 必填且不能为 0")
    return code.lower(), qty, num


def _check_sum(row: dict, total: Decimal, field: str) -> None:
    # 生单、红字退库的请求数量是正数而保存后是负数，按绝对值比。修改行可以不带数量，由桥按现有数量核对。
    raw = next((value for value in (_find(row, "iquantity"), _find(row, "quantity")) if value is not None), None)
    if raw is None:
        return
    line = abs(_number(raw, field.rsplit(".", 1)[0]))
    if round(line, 6) != total:
        raise FieldValueError(field, f"各货位数量合计 {total.normalize():f} 与明细行数量 {line.normalize():f} 不一致")


def _check_serials(row: dict, value: object, field: str) -> None:
    """一行多个货位时分不清哪个序列号在哪个货位；修改的行（有 op）只有一个货位、或在清空序列号时可以同用。"""
    serials = _find(row, "serials")
    if serials is None or _find(row, "op") is not None and (serials == [] or isinstance(value, list) and len(value) == 1):
        return
    raise FieldValueError(field, "填 serials 的行不能填 positions" if _find(row, "op") is None else "填 serials 的行只能给一个货位")


def _check(row: dict, value: object, field: str) -> None:
    if _find(row, "cposition") is not None:
        raise FieldValueError(field, "positions 与 cposition 只能给一个")
    _check_serials(row, value, field)
    if not isinstance(value, list) or not 1 <= len(value) <= POSITIONS_MAX:
        raise FieldValueError(field, f"positions 必须是 1 到 {POSITIONS_MAX} 项的数组")
    items = [_item(item, f"{field}.{index}") for index, item in enumerate(value)]
    codes = [code for code, _, _ in items]
    for index, code in enumerate(codes):
        if code in codes[:index]:
            raise FieldValueError(f"{field}.{index}.cposcode", "货位重复：" + code)
    if len({qty > 0 for _, qty, _ in items}) > 1 or len({num for _, _, num in items}) > 1:
        raise FieldValueError(field, "各货位的数量方向须一致，件数 inum 须全部填写或全部留空")
    _check_sum(row, abs(sum(qty for _, qty, _ in items)), field)


def without_positions(kind: str, lines: list[dict] | None, at: str = "lines") -> list[dict]:
    """校验各行的 positions，返回去掉它的行副本。不能指定货位的类型原样返回，由 nested_lines 按「不能嵌套」拒绝。
    at 是行数组的路径（多来源时 sources.<i>.lines）。"""
    if kind not in POSITION_KINDS:
        return list(lines or [])
    rest = []
    for index, row in enumerate(lines or []):
        key = next((name for name in row if name.lower() == POSITIONS_KEY), None)
        if key is not None:
            _check(row, row[key], f"{at}.{index}.{POSITIONS_KEY}")
        rest.append({name: value for name, value in row.items() if name != key})
    return rest


# 接口文档里一条货位记录的形状。
POSITION_ITEM: dict[str, object] = {
    "type": "object",
    "required": ["cposcode", "iquantity"],
    "additionalProperties": False,
    "properties": {
        "cposcode": {"type": "string", "minLength": 1, "maxLength": _CODE_MAX, "description": "货位编码"},
        "iquantity": {"type": ["number", "string"], "description": "该货位的主计量数量"},
        "inum": {"type": ["number", "string"], "description": "该货位的件数；省略时按数量分摊"},
        **{name: {"type": ["string", "null"], "description": "须与明细行一致"} for name in sorted(_LINE_COLUMNS)},
    },
}
