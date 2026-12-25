"""请求里值可以是数组的字段，按单据类型登记，分表头和明细行（与桥 NestedFields、客户端 u8co_rows 的表一致）：
检验单（来料、产品、其他检验单）表头的 items（检验项目）；物料清单明细行的 substitutes（替代料）、locators（定位符）；
生产订单修改明细行的 allocations（子件的替代料，项内再嵌 substitutes 数组和 defines 对象）、components（修改时子件增删改，新增时给子件；项内只有标量）；
入出库单明细行的 positions（一行多个货位，co_models_positions），入出库单、调拨单明细行的 serials（序列号字符串数组，co_models_serials）。
其余字段的值只能是字符串、数字或布尔；数组里每项的形状由各类型自己的校验细查。
"""

from __future__ import annotations

from typing import Any

from u8co_api.co_gen_qm import CHECK_KINDS
from u8co_api.co_models_positions import POSITION_KINDS, POSITIONS_KEY
from u8co_api.co_models_serials import SERIALS_KEY
from u8co_api.co_models_types import Cell

NESTED_HEAD: dict[str, tuple[str, ...]] = {kind: ("items",) for kind in CHECK_KINDS}
NESTED_LINES: dict[str, tuple[str, ...]] = {
    "bom": ("substitutes", "locators"),
    "production_order": ("allocations", "components"),
    **{kind: (POSITIONS_KEY, SERIALS_KEY) for kind in POSITION_KINDS},
    "transfer": (SERIALS_KEY,),
}
# 明细的值：标量，或（登记过的字段）对象数组；数组项里的值可以再是对象数组或对象（项的形状由各类型自己的校验细查）。
ItemCell = Cell | list[dict[str, Any]] | dict[str, Any]
# 库存单据行的 serials 是字符串数组（co_models_serials 细查）。
LineCell = Cell | list[dict[str, ItemCell]] | list[str]


def _nested(kind: str, row: dict, table: dict[str, tuple[str, ...]], where: str) -> None:
    allowed = table.get(kind, ())
    for key, value in row.items():
        if isinstance(value, list) and key.lower() not in allowed:
            raise ValueError(where + "的值不能嵌套：" + key)


def nested_head(kind: str, head: dict | None) -> None:
    """表头只有登记过的字段（检验单的 items）可以是数组。"""
    _nested(kind, head or {}, NESTED_HEAD, "表头")


def nested_lines(kind: str, lines: list[dict] | None) -> None:
    """明细行只有登记过的字段（物料清单的 substitutes、locators，生产订单的 allocations）可以是数组。"""
    for row in lines or []:
        _nested(kind, row, NESTED_LINES, "明细")


def nested_cells(kind: str, head: dict | None, lines: list[dict] | None) -> None:
    nested_head(kind, head)
    nested_lines(kind, lines)
