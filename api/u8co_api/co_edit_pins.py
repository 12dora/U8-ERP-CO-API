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

import re

from u8co_api.co_doctext import section
from u8co_api.co_sale_pins import check_extra_value, check_optional_unit, check_sale_order_pins, is_extra_define
from u8co_api.errors import FieldValueError

DISPATCH_EDIT_PINS_HELP = section(
    "发货单修改 / 变更的表头扩展自定义项",
    (
        "发货单修改（vouchers/update）和变更（vouchers/change）的表头另收扩展自定义项 chdefineN（DispatchList_extradefine，"
        "N 为 1–99，不带前导零），列须在账套里存在",
        "字符串（最长 120，且不超过列宽）或有限数值，数值列、日期列（yyyy-MM-dd）按列类型核对",
        "空串等同于省略：不写入、不清空；不接受 JSON null",
        "与表头其它修改同一事务保存后写入并回读，与请求不同回滚 409；预演同样写入、回读后回滚",
    ),
)
SALE_OUT_EDIT_PINS_HELP = section(
    "销售出库单修改的扩展自定义项",
    (
        "未审核、来源为发货单的销售出库单（vouchers/update type=sale_out）的表头收 chdefineN（rdrecord32_extradefine），"
        "表体收 cbdefineN（rdrecords32_extradefine），N 为 1–99；可以只改这些",
        "未审核且已有下游销售发票时，仅修改表头自定义项（cdefine1–16 / chdefineN，无其他表头字段、表体行、改单号与复合修改）照收；"
        "其他字段仍返回 409；已审核出库单 U8 拒绝直接修改（未开票时可带 reverify / unverify）",
        "形状、空串、核对与回滚同发货单；来源为库存的销售出库单不收扩展自定义项（400）",
        "vouchers/load 和预演的 docs 带回这些列",
    ),
)

# 修改路径连不带编号的 chdefine / cbdefine 也按无效自定义项拒绝；新增、生单路径（co_sale_pins）只认带编号的。
_LOOKS_EXTRA = re.compile(r"^chdefine\d*$")
_LOOKS_BODY_EXTRA = re.compile(r"^cbdefine\d*$")


def check_dispatch_head_pins(head: dict | None) -> None:
    """发货单、销售出库单修改表头的扩展自定义项 chdefineN；其余表头字段由桥的修改名单判断。"""
    for key, value in (head or {}).items():
        low = key.lower()
        if _LOOKS_EXTRA.fullmatch(low) is None:
            continue
        path = f"head.{low}"
        if not is_extra_define(low, "h"):
            raise FieldValueError(path, path + " 不是有效的自定义项")
        if value is not None:
            check_extra_value(path, value)


def check_line_extra_pins(row: dict | None, index: int) -> None:
    """销售出库单表体行的扩展自定义项 cbdefineN（N=1–99，字符串最长 120 或有限数值）。"""
    for key, value in (row or {}).items():
        low = key.lower()
        if _LOOKS_BODY_EXTRA.fullmatch(low) is None:
            continue
        path = f"lines.{index}.{low}"
        if not is_extra_define(low, "b"):
            raise FieldValueError(path, path + " 不是有效的自定义项")
        if value is not None:
            check_extra_value(path, value)


def has_update_fields(kind: str, row: dict, fields: list[str]) -> bool:
    """发货单修改行中空白 cunitid 等同未传；判断是否还剩其它可改字段。"""
    if kind != "dispatch":
        return bool(fields)
    return any(not (key.lower() == "cunitid" and isinstance(row.get(key), str) and not row[key].strip()) for key in fields)


def check_update_pins(kind: str, head: dict | None, lines: list[dict] | None) -> None:
    """vouchers/update 的落库核对字段：销售订单表头与 op 行，发货单表头 chdefineN，销售出库单表头 chdefineN 与表体 cbdefineN。"""
    if kind == "sale_order":
        check_sale_order_pins(head, lines, edit=True)
    elif kind == "dispatch":
        check_dispatch_head_pins(head)
        for index, row in enumerate(lines or ()):
            if isinstance(row, dict) and str(row.get("op", "")).lower() != "delete":
                check_optional_unit(row, f"lines.{index}")
    elif kind == "sale_out":
        check_dispatch_head_pins(head)
        for index, row in enumerate(lines or ()):
            if isinstance(row, dict):
                check_line_extra_pins(row, index)
