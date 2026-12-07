"""单据修改（vouchers/update）的落库核对字段在 API 层的形状检查。

- 销售订单：表头、op 行的核对字段（co_sale_pins.check_sale_order_pins，修改时空串表示清空）。
- 发货单、来源为发货单的销售出库单：表头扩展自定义项 chdefineN（DispatchList_extradefine / rdrecord32_extradefine，
  N = 1–99，不带前导零），字符串（最长 120）或有限数值；
  空串同生单，等于没给（不写、不清空）；JSON null 由请求模型拒绝（直接调桥时桥的 JSON 检查同样 400）；
  布尔值 400（桥同样拒绝）。
  编号不合法（chdefine0、chdefine07、chdefine100）400。
  列是否存在、实际列宽与类型、保存后回读，由桥判断（SalePins，400 / 409）。
键名不分大小写，与桥一致。
"""

from __future__ import annotations

import math
import re

from u8co_api.co_doctext import section
from u8co_api.co_sale_pins import check_sale_order_pins
from u8co_api.errors import FieldValueError

DISPATCH_EDIT_PINS_HELP = section(
    "发货单修改的表头扩展自定义项",
    (
        "未审核发货单（vouchers/update type=dispatch）的表头另收扩展自定义项 chdefineN（DispatchList_extradefine，"
        "N 为 1–99，不带前导零），列须在账套里存在",
        "字符串（最长 120，且不超过列宽）或有限数值，数值列、日期列（yyyy-MM-dd）按列类型核对",
        "空串等于没给：不写、不清空；JSON null 不接受",
        "与表头其它修改同一事务保存后写入并回读，与请求不同回滚 409；预演同样写入、回读后回滚",
        "已审核发货单的变更（vouchers/change）不收",
    ),
)
SALE_OUT_EDIT_PINS_HELP = section(
    "销售出库单修改的表头扩展自定义项",
    (
        "未审核、来源为发货单的销售出库单（vouchers/update type=sale_out）的表头另收扩展自定义项 chdefineN"
        "（rdrecord32_extradefine，N 为 1–99）；可以只改这些",
        "形状、空串、核对与回滚同发货单；来源为库存的销售出库单不收（400）",
        "vouchers/load 和预演的 docs 表头带回这些列",
    ),
)

_TEXT_MAX = 120
_NUM_MAX = 10**12
_HEAD_EXTRA = re.compile(r"^chdefine([1-9]|[1-9][0-9])$")
_LOOKS_EXTRA = re.compile(r"^chdefine\d*$")


def _number(value: object) -> bool:
    # 先比范围再看是否有限：JSON 的大整数转浮点会 OverflowError。
    if type(value) is int:
        return abs(value) <= _NUM_MAX
    return type(value) is float and math.isfinite(value) and abs(value) <= _NUM_MAX


def _value(path: str, value: object) -> None:
    if type(value) is str:
        if len(value.strip()) > _TEXT_MAX:
            raise FieldValueError(path, path + " 超长：最多 120 个字符")
        return
    if not _number(value):
        raise FieldValueError(path, path + " 必须是字符串或数值")


def check_dispatch_head_pins(head: dict | None) -> None:
    """发货单、销售出库单修改表头的扩展自定义项 chdefineN；其余表头字段由桥的修改名单判断。"""
    for key, value in (head or {}).items():
        low = key.lower()
        if _LOOKS_EXTRA.fullmatch(low) is None:
            continue
        path = f"head.{low}"
        if _HEAD_EXTRA.fullmatch(low) is None:
            raise FieldValueError(path, path + " 不是有效的自定义项")
        if value is not None:
            _value(path, value)


def refuse_change_pins(data: object) -> object:
    """vouchers/change：发货单表头扩展自定义项 chdefineN 一律不收（含空串与编号不合法的），与桥一致 400「不能修改字段 x」。"""
    if not isinstance(data, dict) or data.get("type") != "dispatch" or not isinstance(data.get("head"), dict):
        return data
    for key in data["head"]:
        low = str(key).lower()
        if _LOOKS_EXTRA.fullmatch(low) is not None:
            raise FieldValueError(f"head.{low}", "不能修改字段 " + str(key))
    return data


def check_update_pins(kind: str, head: dict | None, lines: list[dict] | None) -> None:
    """vouchers/update 的落库核对字段：销售订单表头与 op 行，发货单、销售出库单表头扩展自定义项。"""
    if kind == "sale_order":
        check_sale_order_pins(head, lines, edit=True)
    elif kind in ("dispatch", "sale_out"):
        check_dispatch_head_pins(head)
