"""销售出库参照发货单（或退货单，红字）按行生单的明细校验。与桥 StockGen.ParseOut 一致。

每行只收 source_line_id（发货单行 iDLsID）、quantity，另可带出库仓库 cwhcode、批号 cbatch、货位 cposition（字符串）、生产与失效日期 dmadedate / dvdate（保质期存货）或多货位 positions（co_models_positions）。
同一发货行可以列多次（按仓库 / 批号 / 货位拆行），（行、仓库、批号、货位、日期）不能重复；仓库能否与发货行不同（库存选项）、
是否批次存货、货位仓库、可用量由桥查。没给仓库的行按发货行的仓库算，只有桥知道，这里只比较请求里的值。
表头 ccode（只限参照发货单）的形状同改单号（co_edit_code）；code_to_head 列出接收最终单号的 chdefineN，与桥 StockGenSaleCode 一致。
"""

from __future__ import annotations

import math
import re

from u8co_api.co_edit_code import keep_code_rest
from u8co_api.co_edit_pins import check_dispatch_head_pins, check_line_extra_pins
from u8co_api.co_sale_pins import _HEAD_DEF, is_extra_define
from u8co_api.errors import FieldValueError

CODE_TO_HEAD = "code_to_head"
ALLOW_OVER = "allow_over_dispatch"
CODE_TO_HEAD_MAX = 99

_ID_MAX = 2147483647
_QTY_MAX = 10**12
_TEXT_KEYS = {"cwhcode": 10, "cbatch": 60, "cposition": 20, "dmadedate": 10, "dvdate": 10}
_LINE_KEYS = frozenset({"source_line_id", "quantity", "positions", "serials", *_TEXT_KEYS})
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


def check_code_to_head(kind: str, names: list[str] | None, head: dict | None) -> None:
    """接收最终单号的表头扩展自定义项：只限销售出库单，chdefine1–99，不重复，也不能同时在 head 里。"""
    if names is None:
        return
    if kind != "sale_out":
        raise FieldValueError(CODE_TO_HEAD, "只有参照生成销售出库单可以给 " + CODE_TO_HEAD)
    taken = {key.strip().lower() for key in head or {}}
    seen: set[str] = set()
    for index, name in enumerate(names):
        path, low = f"{CODE_TO_HEAD}.{index}", name.strip().lower()
        if not is_extra_define(low, "h"):
            raise FieldValueError(path, CODE_TO_HEAD + " 只收表头扩展自定义项 chdefine1–chdefine99")
        if low in seen:
            raise FieldValueError(path, "字段重复 " + low)
        if low in taken:
            raise FieldValueError(path, f"{low} 不能同时在 head 和 {CODE_TO_HEAD} 里给出")
        seen.add(low)


def drop_null_wh(value: object) -> object:
    """明细行的出库仓库 cwhcode 给 null 算没给（与桥 StockGen.DropNullWh 一致）；重复给出的和其余原样交模型校验。"""
    if not isinstance(value, dict) or value.get("type") != "sale_out" or not isinstance(value.get("lines"), list):
        return value
    return {**value, "lines": [_drop_row_wh(row) for row in value["lines"]]}


def _drop_row_wh(row: object) -> object:
    if not isinstance(row, dict):
        return row
    keys = [k for k in row if str(k).lower() == "cwhcode"]
    return {k: v for k, v in row.items() if k != keys[0]} if len(keys) == 1 and row[keys[0]] is None else row


def check_allow_over(kind: str, blue_lines: bool, allow: bool | None) -> None:
    """按库存选项超发：只限销售出库单；为 true 时须参照发货单并带 lines（与桥 StockGen.ParseOutCode 一致）。"""
    if allow is None:
        return
    if kind != "sale_out":
        raise FieldValueError(ALLOW_OVER, "只有参照生成销售出库单可以给 " + ALLOW_OVER)
    if allow and not blue_lines:
        raise FieldValueError(ALLOW_OVER, "只有参照发货单按行（lines）生成销售出库单可以给 " + ALLOW_OVER)


def check_sale_out_gen(source: str, head: dict | None, lines: list[dict] | None) -> None:
    """参照生成销售出库单：表头（另收单号 ccode，红字不收）和按行部分生成的明细（可省）。"""
    rest = keep_code_rest("sale_out", head)
    if source == "sale_return" and len(rest) < len(head or {}):
        raise FieldValueError("head.ccode", "参照退货单生成红字销售出库单不支持指定单号")
    check_sale_out_head({key: (head or {})[key] for key in rest})
    if lines is not None:
        check_sale_out(lines)


def check_sale_out(lines: list[dict]) -> None:
    """1 到 VOUCHER_LINES_MAX 行；（source_line_id、cwhcode、cbatch、cposition、日期）不能重复；另收表体扩展自定义项 cbdefine1–99。"""
    if not lines:
        raise ValueError("必须指定明细")
    seen: set[tuple] = set()
    for index, row in enumerate(lines):
        found = _keys(row, index)
        key = (_line_id(row), *(_text(found, name) for name in _TEXT_KEYS))
        _quantity(row.get("quantity"))
        if key in seen:
            raise ValueError("明细行重复")
        seen.add(key)
