"""生成单据上的自定义项：表头 cdefine1–16、表体 cdefine22–37 的键名与取值（不分大小写），与桥 GenDefines 一致。

类型由 U8 固定：日期（yyyy-MM-dd）、整数、数值、文本。空串即留空，不给的由桥取来源单据的同名列。
"""

from __future__ import annotations

import re
from datetime import date
from decimal import Decimal, InvalidOperation

_NAME = re.compile(r"cdefine([1-9]\d?)")
_DAY = re.compile(r"\d{4}-\d{2}-\d{2}")
_DATES = frozenset({4, 6, 36, 37})
_INTS = frozenset({5, 15, 34, 35})
_FLOATS = frozenset({7, 16, 26, 27})
_INT_MAX = 2147483647


def _number_of(low: str) -> int:
    found = _NAME.fullmatch(low)
    return int(found.group(1)) if found else 0


def head_define(low: str) -> bool:
    return 1 <= _number_of(low) <= 16


def line_define(low: str) -> bool:
    return 22 <= _number_of(low) <= 37


def is_day(text: str) -> bool:
    if _DAY.fullmatch(text) is None:
        return False
    try:
        date.fromisoformat(text)
    except ValueError:
        return False
    return True


def number(value: object) -> Decimal | None:
    """数字或数字文本；其余为 None。"""
    if value is None or type(value) is bool:
        return None
    try:
        found = Decimal(str(value).strip())
    except InvalidOperation:
        return None
    return found if found.is_finite() else None


def check_defines(row: dict) -> None:
    """自定义项的取值；不是自定义项的键不管。"""
    for key, value in row.items():
        at = _number_of(key.lower())
        text = "" if value is None else str(value).strip()
        if at == 0 or not text:
            continue
        if at in _DATES and not is_day(text):
            raise ValueError(key + "：日期型自定义项必须是 yyyy-MM-dd")
        if at in _FLOATS and number(value) is None:
            raise ValueError(key + "：数值型自定义项必须是数")
        if at in _INTS:
            found = number(value)
            if found is None or found != int(found) or abs(found) > _INT_MAX:
                raise ValueError(key + "：整数型自定义项必须是整数")
