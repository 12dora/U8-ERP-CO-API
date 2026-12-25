"""两列主键档案的编码格式（桥 ArcPair）：编码 "<第一段>:<第二段>"。"""

from __future__ import annotations

import re

from u8co_api.co_models_arc_partner import PARTNER_OPEN, PARTNER_PAIR
from u8co_api.co_models_arc_sa import SA_PAIR

# 档案 → (第一段最大长度, 第二段最大长度, 写法)。
PAIR = {
    "customer_address": (20, 30, "<客户编码>:<地址编码>"),
    "user_define": (10, 400, "<自定义项号>:<档案值>"),
    "customer_inventory": (20, 60, "<客户编码>:<存货编码>"),
    "vendor_inventory": (20, 60, "<供应商编码>:<存货编码>:<供应类型>"),
    "warehouse_inventory": (10, 60, "<仓库编码>:<存货编码>"),
    "inventory_position": (60, 20, "<存货编码>:<货位编码>"),
    **PARTNER_PAIR,
    **SA_PAIR,
}
# 有第三段的：最后一个冒号之后是一位数字（供应类型 1 采购、2 委外、3 进口），桥 ArcPair.Third。
_THIRD = {"vendor_inventory": ("1", "2", "3")}
# 段内的冒号写成 \:、反斜杠写成 \\（与批次档案编码同一写法，桥 ArcPair.Escaped）。
_ESCAPED = frozenset({"warehouse_inventory", "inventory_position"})
_SEGMENT = r"((?:[^:\\]|\\[:\\])*)"
_ESCAPED_CODE = re.compile(f"{_SEGMENT}:{_SEGMENT}")


def _parts(archive: str, code: str, label: str) -> tuple[str, str, str]:
    """(第一段, 分隔符, 第二段)：转义的档案按未转义的冒号拆开并还原，其余按第一个冒号拆。"""
    if archive in _ESCAPED:
        match = _ESCAPED_CODE.fullmatch(code)
        if match is None:
            return code, "", ""
        first, second = (re.sub(r"\\(.)", r"\1", part) for part in match.groups())
        return first, ":", second
    first, sep, second = code.partition(":")
    if archive in _THIRD:
        second, _, third = second.rpartition(":")
        if third not in _THIRD[archive]:
            raise ValueError(f"{label} 必须写成 {PAIR[archive][2]}，最后一段是 1 到 {len(_THIRD[archive])} 的整数")
    return first, sep, second


def check_pair(archive: str, code: str, label: str) -> None:
    """两段各 1 到该列长度个字符，首尾没有空白（桥 ArcPair.Split）。"""
    first_max, second_max, form = PAIR[archive]
    first, sep, second = _parts(archive, code, label)
    # 客户联系人新增的第二段可以为空（U8 自动编号，桥 ArcPair.OpenSecond）；其他操作由 check_partner_write 和桥再拒绝。
    low = 0 if archive in PARTNER_OPEN else 1
    for part, limit, least in ((first, first_max, 1), (second, second_max, low)):
        if sep != ":" or not least <= len(part) <= limit or part.strip() != part:
            escape = "，段内的冒号写成 \\:，反斜杠写成 \\\\" if archive in _ESCAPED else ""
            raise ValueError(f"{label} 必须写成 {form}，两段长度分别不超过 {first_max} 和 {second_max}，前后不能有空格{escape}")
