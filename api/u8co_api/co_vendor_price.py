"""供应商存货调价单（vendor_price_adjust，采购管理卡片 pu03）新增、修改的专用校验。与桥 PuPriceReq 一致。

行上 operationtype：0 新增价格（缺省）、1 变价、2 删除价格；1、2 必须带 ipriceid（供应商存货价格行，reports/price_list 的 id）。
overwrite 对应 U8 客户端「价格已存在，是否覆盖」的确认，只有本类型收。
"""

from __future__ import annotations

import math
import re
from typing import Annotated

from pydantic import Field, StrictBool

from u8co_api.co_line_ops import LINE_CONTROL_KEYS

KIND = "vendor_price_adjust"
OVERWRITE_HELP = (
    "只用于供应商存货调价单：价格表里已有同样的价格时，true 表示确认覆盖；"
    "缺省按 409 u8_rejected（detail.reason=price_exists）返回 U8 原文"
)
_DATE = re.compile(r"\d{4}-\d{2}-\d{2}")
_NUMBERED = re.compile(r"(cdefine|cfree)([1-9]\d?)")
_HEAD = frozenset({"ddate", "cpersoncode", "cdepcode", "cmainmemo", "btaxcost", "isupplytype"})
_LINE = frozenset(
    {
        "operationtype", "ipriceid", "cvencode", "cinvcode", "dstartdate", "denddate", "bsales", "fminquantity",
        "iunitprice", "itaxunitprice", "itaxrate", "cexch_name", "ctermcode", "cbodymemo", "bendpricelist",
    }
)
_RANGES = {
    "btaxcost": (0, 1), "isupplytype": (1, 4), "operationtype": (0, 2), "bsales": (0, 1), "bendpricelist": (0, 1),
    "ipriceid": (1, 2147483647),
}
_AMOUNTS = {"iunitprice": 1e12, "itaxunitprice": 1e12, "itaxrate": 999.999999, "fminquantity": 1e12}
_FLAGS = frozenset({"btaxcost", "bsales", "bendpricelist"})  # 只有开关字段收布尔
OverwriteFlag = Annotated[StrictBool | None, Field(description=OVERWRITE_HELP)]


def check_overwrite(kind: str, overwrite: bool | None) -> None:
    if overwrite is not None and kind != KIND:
        raise ValueError("只有供应商存货调价单收 overwrite")


def _allowed(key: str, head: bool) -> bool:
    if key in (_HEAD if head else _LINE):
        return True
    match = _NUMBERED.fullmatch(key)
    if match is None:
        return False
    number = int(match.group(2))
    if match.group(1) == "cfree":
        return not head and number <= 10
    return 1 <= number <= 16 if head else 22 <= number <= 37


def _number(key: str, value: object) -> float:
    accepted = isinstance(value, (int, float, str)) and (key in _FLAGS or not isinstance(value, bool))
    try:
        number = float(value) if accepted else math.nan
    except ValueError:
        number = math.nan
    if not math.isfinite(number):
        raise ValueError(key + " 必须是数字")
    return number


def _value(key: str, value: object) -> None:
    if key in ("ddate", "dstartdate", "denddate"):
        if key == "denddate" and value in ("", None):  # 清空失效日期
            return
        if type(value) is not str or _DATE.fullmatch(value) is None:
            raise ValueError(key + " 必须是 yyyy-MM-dd")
    elif key in _RANGES:
        low, high = _RANGES[key]
        number = _number(key, value)
        if number != int(number) or not low <= number <= high:
            raise ValueError(f"{key} 必须是 {low} 到 {high} 的整数")
    elif key in _AMOUNTS and not 0 <= _number(key, value) <= _AMOUNTS[key]:
        raise ValueError(key + " 不能小于 0 或超出范围")


def _fields(row: dict | None, head: bool) -> dict[str, object]:
    out: dict[str, object] = {}
    for name, value in (row or {}).items():
        key = name.lower()
        if not _allowed(key, head):
            raise ValueError("不能设置字段 " + name)
        _value(key, value)
        out[key] = value
    if "iunitprice" in out and "itaxunitprice" in out:
        raise ValueError("iunitprice 和 itaxunitprice 只能填一个")
    return out


def _filled(row: dict[str, object], key: str) -> bool:
    return row.get(key) is not None and str(row[key]).strip() != ""


def _new_line(row: dict) -> None:
    line = _fields(row, False)
    operation = int(_number("operationtype", line.get("operationtype", 0)))
    if operation == 0:
        if not _filled(line, "cvencode") or not _filled(line, "cinvcode"):
            raise ValueError("新增价格的行必须有 cvencode、cinvcode")
        if "iunitprice" not in line and "itaxunitprice" not in line:
            raise ValueError("新增价格的行必须有 iunitprice 或 itaxunitprice")
        if "ipriceid" in line:
            raise ValueError("新增价格的行不能带 ipriceid")
        return
    if "ipriceid" not in line:
        raise ValueError("变价、删除必须给 ipriceid")
    if operation == 2:
        _notes_only(line)


def _notes_only(line: dict[str, object]) -> None:
    for key in line:
        if key not in ("operationtype", "ipriceid", "cbodymemo") and not key.startswith("cdefine"):
            raise ValueError("删除价格的行不能带 " + key)


def check_vendor_price_create(kind: str, head: dict | None, lines: list[dict]) -> None:
    if kind != KIND:
        return
    _fields(head, True)
    for row in lines:
        _new_line(row)


def check_vendor_price_update(kind: str, head: dict | None, lines: list[dict] | None) -> None:
    """修改：add 行同新增；update 行不能改调价方式和价格行（op、line_id 由通用校验）。"""
    if kind != KIND:
        return
    _fields(head, True)
    for row in lines or []:
        fields = {key: value for key, value in row.items() if key not in LINE_CONTROL_KEYS}
        if row.get("op") == "add":
            _new_line(fields)
        elif row.get("op") == "update":
            line = _fields(fields, False)
            if "operationtype" in line or "ipriceid" in line:
                raise ValueError("已有行不能改 operationtype、ipriceid，请删除该行后新增")
