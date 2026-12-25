"""调拨单参照调拨申请单（vouchers/generate，type=transfer，source_type=transfer_request）的请求校验，与桥 StockGenTr 一致。

表头只收 dTVDate（yyyy-MM-dd）、cMemo、cODepCode、cIDepCode、cPersonCode、cORdCode、cIRdCode、cDefine1–16，可省略；
仓库取自申请单，不能填。表体 1 到 VOUCHER_LINES_MAX 行，只收 source_line_id（申请单行 autoID）、quantity（大于 0、最多 6 位小数）、cbMemo，
以及调出、调入货位 cOutPosCode、cInPosCode 和保质期列（_LOT_KEYS）；货位、日期是否成立由桥和 U8 核对。
"""

from __future__ import annotations

import re

from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.co_line_ops import lowered_keys
from u8co_api.co_stmisc import check_stmisc_qty

_HEAD_KEYS = frozenset({"dtvdate", "cmemo", "codepcode", "cidepcode", "cpersoncode", "cordcode", "cirdcode"})
# 与桥 StockDom.TransferLotField 相同。
_LOT_KEYS = frozenset({
    "coutposcode", "cinposcode", "dmadedate", "ddisdate", "imassdate", "cmassunit",
    "iexpiratdatecalcu", "cexpirationdate", "dexpirationdate",
})
_LINE_KEYS = frozenset({"source_line_id", "quantity", "cbmemo", "serials"}) | _LOT_KEYS
_DEFINE = re.compile(r"cdefine([1-9]|1[0-6])")
_DATE = re.compile(r"\d{4}-\d{2}-\d{2}")
_ID_MAX = 2147483647


def _head(head: dict | None) -> None:
    for low, value in lowered_keys(head or {}).items():
        if low not in _HEAD_KEYS and _DEFINE.fullmatch(low) is None:
            raise ValueError("不能设置字段 " + low)
        if low == "dtvdate" and (not isinstance(value, str) or _DATE.fullmatch(value) is None):
            raise ValueError("dTVDate 必须是 yyyy-MM-dd")


def _line(raw_row: dict, seen: set[int]) -> None:
    row = lowered_keys(raw_row)
    for key in row:
        if key not in _LINE_KEYS:
            raise ValueError("不能设置字段 " + key)
    raw = row.get("source_line_id")
    if type(raw) is not int or raw < 1 or raw > _ID_MAX:
        raise ValueError("source_line_id 无效")
    if raw in seen:
        raise ValueError("来源明细重复")
    seen.add(raw)
    if "quantity" not in row:
        raise ValueError("缺少 quantity")
    check_stmisc_qty(row["quantity"], False)


def check_transfer_gen(head: dict | None, lines: list[dict] | None) -> None:
    _head(head)
    if not lines or len(lines) > VOUCHER_LINES_MAX:
        raise ValueError(f"lines 必须是 1 到 {VOUCHER_LINES_MAX} 行")
    seen: set[int] = set()
    for row in lines:
        _line(row, seen)
