"""销售报价单（sale_quote，销售管理卡片 16）新增和销售订单参照报价单的专用校验。与桥 SaleQuoteFields、SaleGenQuote 一致。

新增：表头必填 cCusCode、cSTCode，表体每行必填 cInvCode、iQuantity（大于 0 的数）；字段名单见 SaleQuoteFields（标准列加
cDefine1–16 / 表体 cFree1–10、cDefine22–37）。修改走通用的行 op（add / update / delete），字段同新增，登录前同样校验；
已有行不能换存货、计量单位或单位组（桥 400，请删行后加行）。
参照生单（type=sale_order，source_type=sale_quote）：表头只收 dDate、cMemo、cDepCode、cPersonCode、dPreDateBT、dPreMoDateBT、
cDefine1–16，表体另收 dPreDate、dPreMoDate、cMemo、cDefine22–37；lines 可省（按各行可订货数量整单生成）。
"""

from __future__ import annotations

import math
import re

from u8co_api.co_line_ops import LINE_CONTROL_KEYS

KIND = "sale_quote"
_DATE = re.compile(r"\d{4}-\d{2}-\d{2}")
_NUMBERED = re.compile(r"(cdefine|cfree)([1-9]\d?)")
_HEAD = frozenset(
    {
        "ccuscode", "cstcode", "cbustype", "cdepcode", "cpersoncode", "cexch_name", "iexchrate", "itaxrate", "ddate",
        "cmemo", "ccusoaddress", "csccode", "cpaycode", "cgatheringplan", "caddcode", "ccuspersoncode",
    }
)
_LINE = frozenset(
    {
        "cinvcode", "iquantity", "inum", "cunitid", "cgroupcode", "igrouptype", "ccomunitcode", "iinvexchrate",
        "iquotedprice", "iunitprice", "itaxunitprice", "imoney", "itax", "isum", "inatunitprice", "inatmoney",
        "inattax", "inatsum", "inatdiscount", "idiscount", "kl", "kl2", "itaxrate", "cmemo",
    }
)
_GEN_HEAD = frozenset({"ddate", "cmemo", "cdepcode", "cpersoncode", "dpredatebt", "dpremodatebt"})
_GEN_LINE = frozenset({"source_line_id", "quantity", "dpredate", "dpremodate", "cmemo"})
_DATES = frozenset({"ddate", "dpredatebt", "dpremodatebt", "dpredate", "dpremodate"})


def _allowed(key: str, listed: frozenset[str], head: bool, free: bool) -> bool:
    low = key.lower()
    if low in listed:
        return True
    match = _NUMBERED.fullmatch(low)
    if match is None:
        return False
    number = int(match.group(2))
    if match.group(1) == "cfree":
        return free and not head and number <= 10
    return 1 <= number <= 16 if head else 22 <= number <= 37


def _check(row: dict | None, listed: frozenset[str], head: bool, free: bool) -> None:
    for key, value in (row or {}).items():
        if not _allowed(key, listed, head, free):
            raise ValueError("不能设置字段 " + key)
        if key.lower() in _DATES and (type(value) is not str or _DATE.fullmatch(value) is None):
            raise ValueError(key + " 必须是 yyyy-MM-dd")


def _quantity(row: dict) -> None:
    """iQuantity 给了就必须是大于 0 的有限数（数字或数字字符串）。"""
    for name, value in row.items():
        if name.lower() != "iquantity" or value is None:
            continue
        try:
            number = float(value) if type(value) in (int, float, str) else math.nan
        except ValueError:
            number = math.nan
        if not math.isfinite(number) or number <= 0:
            raise ValueError(name + " 必须是大于 0 的数")


def _filled(row: dict, key: str) -> bool:
    for name, value in row.items():
        if name.lower() == key:
            return value is not None and str(value).strip() != ""
    return False


def check_quote_create(kind: str, head: dict | None, lines: list[dict]) -> None:
    if kind != KIND:
        return
    _check(head, _HEAD, True, False)
    for key in ("ccuscode", "cstcode"):
        if not _filled(head or {}, key):
            raise ValueError("销售报价单表头必须有 " + {"ccuscode": "cCusCode", "cstcode": "cSTCode"}[key])
    for row in lines:
        _check_line(row)


def _check_line(row: dict) -> None:
    _check(row, _LINE, False, True)
    if not _filled(row, "cinvcode") or not _filled(row, "iquantity"):
        raise ValueError("销售报价单每行必须有 cInvCode、iQuantity")
    _quantity(row)


def check_quote_update(kind: str, head: dict | None, lines: list[dict] | None) -> None:
    """修改：表头、行字段名单与日期格式同新增；add 行必填 cInvCode、iQuantity；iQuantity 须大于 0（op、line_id 由通用校验）。"""
    if kind != KIND:
        return
    _check(head, _HEAD, True, False)
    for row in lines or []:
        fields = {key: value for key, value in row.items() if key not in LINE_CONTROL_KEYS}
        if row.get("op") == "add":
            _check_line(fields)
        elif row.get("op") == "update":
            _check(fields, _LINE, False, True)
            _quantity(fields)


def check_quote_gen(head: dict | None, lines: list[dict]) -> None:
    """销售订单参照报价单：表头、表体名单（source_line_id、quantity 的形状由通用生单校验）。"""
    _check(head, _GEN_HEAD, True, False)
    for row in lines:
        _check(row, _GEN_LINE, False, False)
