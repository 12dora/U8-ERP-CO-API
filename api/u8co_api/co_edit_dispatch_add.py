"""生单销售单据修改新增行（vouchers/update 的 op=add）的按类型校验。与桥 SaleEditMore.ReadAdd 一致。

- dispatch：参照本单来源销售订单行（iSOsID），必填 source_line_id、iQuantity、cWhCode，另收价格 / 税率 / 折扣、cbatch、cmemo、cfree1–10、cdefine22–37。
- sale_return：参照蓝字发货行（iDLsID），必填 source_line_id、iQuantity，可选 cWhCode、价格 / 税率 / 折扣、cmemo、cdefine22–37。
- sale_invoice：参照发货行 / 退货行（iDLsID），必填 source_line_id、iQuantity，可选价格 / 税率 / 折扣、cmemo、cdefine22–37。
每个类型独立登记自己的允许集合与是否必填仓库；其他族（如采购 / 库存）可按同样结构接入。
"""

from __future__ import annotations

import math
import re

_PRICE_KEYS = frozenset({"itaxunitprice", "iunitprice", "isum", "itaxrate", "kl", "kl2", "idiscount", "iquotedprice"})
_BASE_KEYS = frozenset({"op", "source_line_id", "iquantity", "cmemo"}) | _PRICE_KEYS
# 类型 → (允许字段集合, 允许编号族, 是否必填仓库)
_ADD_SPECS: dict[str, tuple[frozenset[str], dict[str, tuple[int, int]], bool]] = {
    "dispatch": (_BASE_KEYS | frozenset({"cwhcode", "cbatch", "cunitid"}), {"cfree": (1, 10), "cdefine": (22, 37)}, True),
    "sale_return": (_BASE_KEYS | frozenset({"cwhcode"}), {"cdefine": (22, 37)}, False),
    "sale_invoice": (_BASE_KEYS, {"cdefine": (22, 37)}, False),
}
_NUMBERED = re.compile(r"(cfree|cdefine)([1-9]\d?)")
_ID_MAX = 2147483647
_QTY_MAX = 10**12


def _allowed(key: str, keys: frozenset[str], spans: dict[str, tuple[int, int]]) -> bool:
    low = key.lower()
    if low in keys:
        return True
    match = _NUMBERED.fullmatch(low)
    if match is None or match.group(1) not in spans:
        return False
    first, last = spans[match.group(1)]
    return first <= int(match.group(2)) <= last


def _value(row: dict, name: str) -> object:
    for key, value in row.items():
        if key.lower() == name:
            return value
    return None


def _source(row: dict, seen: set[int]) -> None:
    raw = _value(row, "source_line_id")
    if type(raw) is not int or raw < 1 or raw > _ID_MAX:
        raise ValueError("新增行必须有 source_line_id（来源行主键）")
    if raw in seen:
        raise ValueError("source_line_id 重复")
    seen.add(raw)


def _quantity(row: dict) -> None:
    raw = _value(row, "iquantity")
    if type(raw) not in (int, float):
        raise ValueError("新增行必须有大于 0 的 iQuantity")
    if not math.isfinite(raw) or raw <= 0 or raw > _QTY_MAX:
        raise ValueError("新增行必须有大于 0 的 iQuantity")


def _warehouse(row: dict) -> None:
    raw = _value(row, "cwhcode")
    if type(raw) is not str or not raw.strip():
        raise ValueError("新增行必须指定仓库 cWhCode")


def _check_add(row: dict, seen: set[int], spec: tuple[frozenset[str], dict[str, tuple[int, int]], bool]) -> None:
    keys, spans, need_wh = spec
    for key in row:
        if not _allowed(key, keys, spans):
            raise ValueError("新增行不能设置字段 " + key)
    _source(row, seen)
    _quantity(row)
    if need_wh:
        _warehouse(row)


def check_dispatch_adds(kind: str, lines: list[dict] | None) -> None:
    """发货单、退货单、销售发票的 add 行按类型白名单校验；其它类型不管。"""
    spec = _ADD_SPECS.get(kind)
    if spec is None or not lines:
        return
    seen: set[int] = set()
    for row in lines:
        if row.get("op") == "add":
            _check_add(row, seen, spec)
