"""生产订单修改明细行上的 components（子件增删改）。与桥 MoCompReq 一致，字段名不分大小写。

每项 op = add / update / delete。update、delete 按 allocate_id（mom_moallocate.AllocateId）定位，inv_code 可作核对值；
add 必填 inv_code、qty。带 components 的行只能有 op、line_id、components，整个请求不能再改行字段、表头备注或替代料。
"""

from __future__ import annotations

import math
from decimal import Decimal, InvalidOperation

from u8co_api.co_models_mo import _date, _get, _only, _qty, _text

COMPS_MAX = 200
_ID_MAX = 2147483647
_SEQ_MAX = 99999
_QTY_MAX = Decimal("1000000000000")
MIX_TEXT = "子件增删改（components）不能与行字段、表头备注、替代料在同一请求中修改，请分两次提交"
_LINE_KEYS = dict.fromkeys(("op", "line_id", "components"))
_EDIT = ("qty", "wh_code", "comp_scrap", "wip_type", "base_qty_n", "base_qty_d", "remark")
_UPDATE_KEYS = dict.fromkeys(("op", "allocate_id", "inv_code", *_EDIT, "start_dem_date", "end_dem_date"))
_ADD_KEYS = dict.fromkeys(("op", "inv_code", "sort_seq", *_EDIT))
_DELETE_KEYS = dict.fromkeys(("op", "allocate_id", "inv_code"))
COMPS_HELP = (
    "行上可带 components（子件增删改，走 U8 生产订单卡片同一套保存，没动的子件保留 AllocateId）："
    "op=update 按 allocate_id 改 qty、wh_code、comp_scrap、wip_type、base_qty_n、base_qty_d、remark、start_dem_date、"
    "end_dem_date（不给的保留，inv_code 可作核对值）；op=add 必填 inv_code、qty，可给 sort_seq（缺省最大行号 + 10）、"
    "wh_code、comp_scrap、wip_type（1–4，缺省 3 领用）、base_qty_n 与 base_qty_d（缺省 子件数量 / 行数量）、remark；"
    "op=delete 按 allocate_id 删除（已领料、有材料出库或领料申请、有质检标记的不能删，409）；"
    "wip_type 只收 1–4，供应类型为 5 的子件不能改、删（409，U8 保存时会生成集合生产订单）",
    "带 components 的行只能有 op、line_id、components，同一请求不能再改行字段、表头备注或替代料；"
    "改动涉及的行须同为未审核或同为已审核（已审核另要「变更」权限）；修改后数量不能小于已领数量；"
    "只对配置为测试账套的账套开放（403 test_account_only / feature_disabled）",
)


def has_components(lines: list[dict] | None) -> bool:
    return any(isinstance(row, dict) and _get(row, "components") is not None for row in lines or [])


def check_mix(head: dict, lines: list[dict]) -> None:
    """带 components 时：表头没有备注，每行都带 components，allocate_id 跨行不重复。"""
    if _get(head, "remark") is not None:
        raise ValueError(MIX_TEXT)
    seen: set[int] = set()
    for row in lines:
        items = _get(row, "components")
        if items is None:
            raise ValueError(MIX_TEXT)
        for item in items if isinstance(items, list) else []:
            ident = _get(item, "allocate_id") if isinstance(item, dict) else None
            if isinstance(ident, int) and not isinstance(ident, bool):
                if ident in seen:
                    raise ValueError(f"allocate_id 重复：{ident}")
                seen.add(ident)


def check_line(row: dict) -> None:
    """带 components 的一行（op、line_id 已查）。"""
    _only(row, _LINE_KEYS)
    items = _get(row, "components")
    if not isinstance(items, list):
        raise ValueError("components 必须是数组")
    if not 1 <= len(items) <= COMPS_MAX:
        raise ValueError(f"components 必须是 1 到 {COMPS_MAX} 项")
    for item in items:
        if not isinstance(item, dict):
            raise ValueError("components 的每一项必须是对象")
        _item(item)


def _item(item: dict) -> None:
    op = _get(item, "op")
    if op == "add":
        _add(item)
    elif op == "update":
        _only(item, _UPDATE_KEYS)
        _ident(item)
        if _fields(item) == 0:
            raise ValueError("修改子件至少要改一个字段")
    elif op == "delete":
        _only(item, _DELETE_KEYS)
        _ident(item)
    else:
        raise ValueError("op 只能是 add、update 或 delete")


def _add(item: dict) -> None:
    _only(item, _ADD_KEYS)
    _text(item, "inv_code", 60, required=True)
    if _get(item, "inv_code") is None or _get(item, "qty") is None:
        raise ValueError("新增子件必填 inv_code、qty")
    seq = _get(item, "sort_seq")
    if seq is not None:
        _int(seq, "sort_seq", 1, _SEQ_MAX)
    if (_get(item, "base_qty_n") is None) != (_get(item, "base_qty_d") is None):
        raise ValueError("base_qty_n、base_qty_d 要么都给，要么都不给")
    _fields(item)


def _ident(item: dict) -> None:
    value = _get(item, "allocate_id")
    if value is None:
        raise ValueError("缺少字段 allocate_id")
    _int(value, "allocate_id", 1, _ID_MAX)
    _text(item, "inv_code", 60, required=True)


def _fields(item: dict) -> int:
    """可改字段的校验；返回给了几项（null 不算）。"""
    if _get(item, "qty") is not None:
        _qty(_get(item, "qty"))
    for key in ("base_qty_n", "base_qty_d"):
        if _get(item, key) is not None:
            _positive(_get(item, key), key)
    if _get(item, "comp_scrap") is not None:
        _rate(_get(item, "comp_scrap"))
    if _get(item, "wip_type") is not None:
        _int(_get(item, "wip_type"), "wip_type", 1, 4)
    _text(item, "wh_code", 10, required=True)
    _text(item, "remark", 255, required=False)
    _dem_dates(item)
    keys = (*_EDIT, "start_dem_date", "end_dem_date")
    return sum(1 for key in keys if _get(item, key) is not None)


def _dem_dates(item: dict) -> None:
    start = _get(item, "start_dem_date")
    end = _get(item, "end_dem_date")
    first = _date(start, "start_dem_date") if start is not None else None
    last = _date(end, "end_dem_date") if end is not None else None
    if first is not None and last is not None and first > last:
        raise ValueError("start_dem_date 不能晚于 end_dem_date")


def _int(value: object, key: str, low: int, high: int) -> None:
    if isinstance(value, bool) or not isinstance(value, int) or not low <= value <= high:
        raise ValueError(f"{key} 必须是 {low} 到 {high} 的整数")


def _number(value: object, key: str) -> Decimal:
    if isinstance(value, bool) or not isinstance(value, int | float):
        raise ValueError(key + " 必须是数")
    if isinstance(value, float) and not math.isfinite(value):
        raise ValueError(key + " 必须是有限数")
    try:
        return Decimal(str(value))
    except InvalidOperation as exc:
        raise ValueError(key + " 必须是数") from exc


def _positive(value: object, key: str) -> None:
    number = _number(value, key)
    if number <= 0 or number > _QTY_MAX:
        raise ValueError(f"{key} 必须是大于 0 且不超过 1000000000000 的数")
    if number != number.quantize(Decimal("0.000001")):
        raise ValueError(key + " 最多 6 位小数")


def _rate(value: object) -> None:
    number = _number(value, "comp_scrap")
    if number < 0 or number >= 100:
        raise ValueError("comp_scrap 必须是 0 到小于 100 的数")
    if number != number.quantize(Decimal("0.001")):
        raise ValueError("comp_scrap 最多 3 位小数")
