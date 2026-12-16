"""销售出库参照发货单（或退货单，红字）按行生单的明细校验。与桥 StockGen.ParseOut 一致。

每行只收 source_line_id（发货单行 iDLsID）、quantity，另可带批号 cbatch、货位 cposition（字符串）。
同一发货行可以列多次（按批号 / 货位拆行），（行、批号、货位）不能重复；是否批次存货、货位仓库、可用量由桥查。
"""

from __future__ import annotations

import math
import re

from u8co_api.co_edit_pins import check_dispatch_head_pins, check_line_extra_pins
from u8co_api.co_sale_pins import _HEAD_DEF, is_extra_define

_ID_MAX = 2147483647
_QTY_MAX = 10**12
_TEXT_KEYS = {"cbatch": 60, "cposition": 20}
_LINE_KEYS = frozenset({"source_line_id", "quantity", *_TEXT_KEYS})
_ISO_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}$")


def _keys(row: dict, index: int) -> dict[str, object]:
    check_line_extra_pins(row, index)
    found: dict[str, object] = {}
    for key, value in row.items():
        low = key.lower()
        if low not in _LINE_KEYS and not is_extra_define(low, "b"):
            raise ValueError("不能设置字段 " + key)
        if low in found:
            raise ValueError("字段重复 " + key)
        found[low] = value
    return found


def _line_id(row: dict) -> int:
    raw = row.get("source_line_id")
    if type(raw) is not int or raw < 1 or raw > _ID_MAX:
        raise ValueError("source_line_id 无效")
    return raw


def _quantity(value: object) -> None:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError("数量无效")
    number = float(value)
    if not math.isfinite(number) or number <= 0 or number > _QTY_MAX:
        raise ValueError("数量无效")


def _text(found: dict[str, object], name: str) -> str:
    value = found.get(name)
    if value is None:
        return ""
    if type(value) is not str:
        raise ValueError(name + " 必须是字符串")
    text = value.strip()
    if len(text) > _TEXT_KEYS[name]:
        raise ValueError(f"{name} 最长 {_TEXT_KEYS[name]} 个字符")
    return text.lower()


def check_sale_out_head(head: dict | None) -> None:
    """销售出库生单表头白名单：ddate、cmemo、cdefine1–16、chdefine1–99（与桥 StockGenSaleHead 一致）。"""
    if not head:
        return
    check_dispatch_head_pins(head)
    seen: set[str] = set()
    for key, value in head.items():
        low = key.lower()
        if low in seen:
            raise ValueError("字段重复 " + key)
        seen.add(low)
        if low == "ddate":
            if type(value) is not str or not _ISO_DATE.fullmatch(value.strip()):
                raise ValueError("ddate 必须是 yyyy-MM-dd")
        elif not (low == "cmemo" or _HEAD_DEF.fullmatch(low) or is_extra_define(low, "h")):
            raise ValueError("不能设置字段 " + key)


def check_sale_out(lines: list[dict]) -> None:
    """1 到 VOUCHER_LINES_MAX 行；（source_line_id、cbatch、cposition）不能重复；另收表体扩展自定义项 cbdefine1–99。"""
    if not lines:
        raise ValueError("必须指定明细")
    seen: set[tuple[int, str, str]] = set()
    for index, row in enumerate(lines):
        found = _keys(row, index)
        key = (_line_id(row), _text(found, "cbatch"), _text(found, "cposition"))
        _quantity(row.get("quantity"))
        if key in seen:
            raise ValueError("明细行重复")
        seen.add(key)
