"""生产订单新增（vouchers/create，type=production_order）的请求校验。与桥 MoCreateReq、MoCreateFields、MoCreateCompReq 一致，
字段名不分大小写。编码是否存在、U8 是否接受由桥和 U8 判断。
"""

from __future__ import annotations

from collections.abc import Callable

from u8co_api.co_models_mo import _date, _get, _only, _text, check_qty, check_rate
from u8co_api.co_models_mo_comps import COMPS_MAX, _int
from u8co_api.co_models_mo_subs import DEFINE_TYPES, check_define

LINES_MAX = 50
_INT_MAX = 2147483647
_SEQ_MAX = 99999
MIX_TEXT = "订单里有行给了 components 时 U8 不展开其他行的物料清单，标准订单行也须给 components，或分成两张订单"
_AUX_TEXT = "给了 aux_unit_code 时 U8 计算子件数量，不收 qty，请给 base_qty_n、base_qty_d"

# 表头：mo_code 省略则 U8 按 MO21 规则自动编号；remark 是各行备注的缺省。「code」在全局禁写名单里，所以单号叫 mo_code。
_HEAD_TEXT = {"mo_code": 30, "remark": 255}
# 表头自定义项 define1–define16：（类型，文本最大长度），类型同 check_define。
_HEAD_DEFINES = {
    **{n: ("s", 20) for n in (1, 2, 3)}, 4: ("d", 0), 5: ("i", 0), 6: ("d", 0), 7: ("f", 0), 8: ("s", 4), 9: ("s", 8),
    10: ("s", 60), **{n: ("s", 120) for n in (11, 12, 13, 14)}, 15: ("i", 0), 16: ("f", 0),
}
_BODY_DEFINES = {n: (kind, 60 if n < 28 else 120) for n, kind in DEFINE_TYPES.items()}
# 行、子件共用的可选字段：自由项、辅计量。
_COMMON_TEXT = {"aux_unit_code": 35, **{f"free{n}": 20 for n in range(1, 11)}}
_COMMON_QTY = ("change_rate", "aux_qty")
_LINE_REQUIRED = ("inv_code", "qty", "start_date", "due_date", "dept_code")
_LINE_TEXT = {
    "inv_code": 60, "start_date": 10, "due_date": 10, "mo_type": 20, "dept_code": 12, "wh_code": 10, "remark": 255,
    "mo_lot": 60, "reason_code": 10, "supply_wh_code": 10, "order_code": 30, "bom_ident": 20, **_COMMON_TEXT,
}
_LINE_INT = {"mo_class": (1, 2), "order_type": (1, 8), "order_line": (1, _INT_MAX), "bom_version": (1, _INT_MAX)}
_LINE_QTY = ("qty", *_COMMON_QTY)
_COMP_TEXT = {"inv_code": 60, "wh_code": 10, "remark": 255, **_COMMON_TEXT}
_COMP_INT = {"sort_seq": (1, _SEQ_MAX), "fv_flag": (0, 1), "product_type": (1, 3), "wip_type": (1, 4)}
_COMP_QTY = ("qty", "base_qty_n", "base_qty_d", *_COMMON_QTY)
_PAIRS = (
    ("order_type", "order_code"), ("order_code", "order_type"), ("order_line", "order_code"),
    ("change_rate", "aux_unit_code"), ("aux_qty", "aux_unit_code"),
)


def _names(defines: dict, *groups: object) -> dict:
    names = dict.fromkeys(f"define{n}" for n in defines)
    for group in groups:
        names.update(dict.fromkeys(group))
    return names


_HEAD_KEYS = _names(_HEAD_DEFINES, _HEAD_TEXT)
_LINE_KEYS = _names(_BODY_DEFINES, _LINE_TEXT, _LINE_INT, _LINE_QTY, ("components",))
_COMP_KEYS = _names(_BODY_DEFINES, _COMP_TEXT, _COMP_INT, _COMP_QTY, ("comp_scrap", "start_dem_date"))


def check_mo_create(head: dict, lines: list[dict]) -> None:
    """不合规抛 ValueError（API 层 422）。"""
    _only(head, _HEAD_KEYS)
    _texts(head, _HEAD_TEXT, ())
    _defines(head, _HEAD_DEFINES)
    if not 1 <= len(lines) <= LINES_MAX:
        raise ValueError("生产订单明细必须是 1 到 50 行")
    for row in lines:
        _check_line(row)
    _check_mix(lines)


def _check_line(row: dict) -> None:
    _only(row, _LINE_KEYS)
    for key in _LINE_REQUIRED:
        if _get(row, key) is None:
            raise ValueError("缺少字段 " + key)
    _fields(row, _LINE_TEXT, _LINE_INT, _LINE_QTY, _LINE_REQUIRED)
    if _date(_get(row, "due_date"), "due_date") < _date(_get(row, "start_date"), "start_date"):
        raise ValueError("due_date 不能早于 start_date")
    if _given(row, "bom_version") and _given(row, "bom_ident"):
        raise ValueError("bom_version、bom_ident 只能给一个")
    comps = _get(row, "components")
    if comps is not None:
        _components(comps)


def _components(items: object) -> None:
    if not isinstance(items, list):
        raise ValueError("components 必须是数组")
    if not 1 <= len(items) <= COMPS_MAX:
        raise ValueError(f"components 必须是 1 到 {COMPS_MAX} 项")
    seqs: set[int] = set()
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            raise ValueError("components 的每一项必须是对象")
        _component(item)
        seq = _get(item, "sort_seq")
        seq = (index + 1) * 10 if seq is None else seq
        if seq in seqs:
            raise ValueError(f"sort_seq 重复：{seq}")
        seqs.add(seq)


def _component(item: dict) -> None:
    _only(item, _COMP_KEYS)
    if _get(item, "inv_code") is None:
        raise ValueError("缺少字段 inv_code")
    _fields(item, _COMP_TEXT, _COMP_INT, _COMP_QTY, ("inv_code",))
    if _get(item, "comp_scrap") is not None:
        check_rate(_get(item, "comp_scrap"), "comp_scrap")
    if _get(item, "start_dem_date") is not None:
        _date(_get(item, "start_dem_date"), "start_dem_date")
    if _given(item, "qty") and _given(item, "aux_unit_code"):
        raise ValueError(_AUX_TEXT)
    if _given(item, "base_qty_n") != _given(item, "base_qty_d"):
        raise ValueError("base_qty_n、base_qty_d 要么都给，要么都不给")
    if not _given(item, "qty") and not _given(item, "base_qty_n"):
        raise ValueError("子件须给 qty，或 base_qty_n 和 base_qty_d")


def _check_mix(lines: list[dict]) -> None:
    """有行给了子件时，没给子件的标准订单行、指定了物料清单的行会被存成没有用料，拒绝。"""
    if all(_get(row, "components") is None for row in lines):
        return
    for row in lines:
        bom = _given(row, "bom_version") or _given(row, "bom_ident")
        if _get(row, "components") is None and (bom or _get(row, "mo_class") != 2):
            raise ValueError(MIX_TEXT)


def _given(row: dict, key: str) -> bool:
    value = _get(row, key)
    return value is not None and not (isinstance(value, str) and not value.strip())


def _fields(row: dict, texts: dict, ints: dict, qtys: tuple, required: tuple) -> None:
    _texts(row, texts, required)
    _each(row, qtys, check_qty)
    for key, (low, high) in ints.items():
        if _get(row, key) is not None:
            _int(_get(row, key), key, low, high)
    _defines(row, _BODY_DEFINES)
    for key, other in _PAIRS:
        if _given(row, key) and not _given(row, other):
            raise ValueError(f"{key} 须与 {other} 同时给出")


def _texts(row: dict, texts: dict, required: tuple) -> None:
    for key, limit in texts.items():
        _text(row, key, limit, required=key in required)


def _each(row: dict, keys: tuple, check: Callable[[object, str], None]) -> None:
    for key in keys:
        if _get(row, key) is not None:
            check(_get(row, key), key)


def _defines(row: dict, defines: dict) -> None:
    for n, (kind, limit) in defines.items():
        key = f"define{n}"
        if _get(row, key) is not None:
            check_define(row, key, _get(row, key), kind, limit)
