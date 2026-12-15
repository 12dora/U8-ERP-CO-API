"""红字销售发票参照退货单或红冲蓝字发票生单的专用校验。与桥 SaleGen.RedInvoice / BlueRedInvoice 一致。

type=sale_invoice、source_type=sale_return：
- 单张给 id（已审核、已开票退货 bneedbill=1 的退货单 DLID）+ 可选 lines（省略表示整张按剩余生成）；
- 多张同客户退货单合开给 sources=[{id: 退货单 DLID, lines: [...]}, ...]（与 id、lines 互斥）。
- 表头可省略，收 cVouchType（26 专票 / 27 普票，省略时取原蓝字发票类型，没有则 26）、dDate（yyyy-MM-dd）、
  cMemo、cDefine1–16、表头扩展自定义项 chdefine1–99。
- 表体每行 source_line_id（退货单行 iDLsID）、正数 quantity（由桥写负数，不超过 |退货数量| − |累计开票数量|），
  另可带 cMemo、cDefine22–37、表体扩展自定义项 cbdefine1–99（不收 isum）。

type=sale_invoice、source_type=sale_invoice（红冲蓝字发票）：
- 仅单张 id + 可选 lines，不收 chdefineN、cbdefineN、isum。
"""

from __future__ import annotations

import math
import re

from u8co_api.co_sale_pins import check_invoice_head_pins, check_line_extra_pins, is_extra_define

_ID_MAX = 2147483647
_QTY_MAX = 10**12
_DATE = re.compile(r"\d{4}-\d{2}-\d{2}")
_NUMBERED = re.compile(r"cdefine([1-9]\d?)")
_HEAD_TEXT = frozenset({"cmemo"})
_LINE_KEYS = frozenset({"source_line_id", "quantity", "cmemo"})


def _define(low: str, first: int, last: int) -> bool:
    match = _NUMBERED.fullmatch(low)
    return match is not None and first <= int(match.group(1)) <= last


def _lowered(row: dict) -> dict:
    found: dict = {}
    for key, value in row.items():
        low = key.lower()
        if low in found:
            raise ValueError("字段重复 " + key)
        found[low] = value
    return found


def _head_field(low: str, value: object, allow_extra: bool) -> None:
    if allow_extra and is_extra_define(low, "h"):
        return
    if low == "cvouchtype":
        if value not in ("26", "27", 26, 27) or type(value) is bool:
            raise ValueError("cVouchType 只能是 26 或 27")
    elif low == "ddate":
        if type(value) is not str or _DATE.fullmatch(value) is None:
            raise ValueError("dDate 必须是 yyyy-MM-dd")
    elif low in _HEAD_TEXT:
        if type(value) is not str:
            raise ValueError(low + " 必须是字符串")
    elif not _define(low, 1, 16):
        raise ValueError("不能设置字段 " + low)


def _check_head(head: dict | None, allow_extra: bool) -> None:
    if allow_extra:
        check_invoice_head_pins(head)
    for low, value in _lowered(head or {}).items():
        _head_field(low, value, allow_extra)


def _line(row: dict, seen: set[int], allow_extra: bool, at: str) -> None:
    if allow_extra:
        check_line_extra_pins(row, at)
    found = _lowered(row)
    for key in found:
        ok = key in _LINE_KEYS or _define(key, 22, 37) or (allow_extra and is_extra_define(key, "b"))
        if not ok:
            raise ValueError("不能设置字段 " + key)
    raw = found.get("source_line_id")
    if type(raw) is not int or raw < 1 or raw > _ID_MAX:
        raise ValueError("source_line_id 无效")
    if raw in seen:
        raise ValueError("source_line_id 重复")
    seen.add(raw)
    qty = found.get("quantity")
    if type(qty) not in (int, float) or not math.isfinite(float(qty)) or not 0 < float(qty) <= _QTY_MAX:
        raise ValueError("数量无效")


def check_red_sale_invoice(head: dict | None, lines: list[dict] | None, allow_extra: bool = False) -> None:
    """表头白名单；lines 省略表示整单，给了就不能是空列表。参照退货单时 allow_extra=True 放行 chdefineN / cbdefineN。"""
    _check_head(head, allow_extra)
    if lines is None:
        return
    if not lines:
        raise ValueError("lines 不能是空列表；整单生成请省略 lines")
    seen: set[int] = set()
    for index, row in enumerate(lines):
        _line(row, seen, allow_extra, f"lines.{index}")


def check_red_sale_sources(head: dict | None, sources: list) -> None:
    """多张退货单合开红字销售发票（source_type=sale_return + sources）：正数 quantity，收 chdefineN / cbdefineN，不收 isum。"""
    _check_head(head, True)
    seen: set[int] = set()
    for s_idx, one in enumerate(sources):
        for l_idx, row in enumerate(one.lines):
            _line(row, seen, True, f"sources.{s_idx}.lines.{l_idx}")
