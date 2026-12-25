"""到货单、采购发票的表头与行校验：参照生单（vouchers/generate）与采购发票无来源新增（vouchers/create）共用。

与桥 PuInvReq、PuGenHead、PuArr 一致。没给的表头、表体字段由桥取来源单据；部门、业务员、采购类型、付款条件、开票单位等
编码是否存在由 U8 保存时核对。采购退货单、到货拒收单只收基本表头，行只收 source_line_id、quantity 和件数 inum。
"""

from __future__ import annotations

from collections.abc import Callable
from typing import TYPE_CHECKING

from u8co_api.co_gen_defines import check_defines, head_define, is_day, line_define, number
from u8co_api.co_models_gen_row import RowValueError, check_at

if TYPE_CHECKING:
    from u8co_api.co_gen_sources import CoGenSource

REF_LINE_KEYS = frozenset({"source_line_id", "quantity"})
PRICE_KEYS = frozenset({"ioricost", "ioritaxcost", "itaxrate"})
PO_SOURCE = "purchase_order"
NUM_KEY = "inum"
_NUM_MAX = 10**12
_RED_KEY = "red"
# 文本字段 → 最长字符数（同桥 PuGenHead.Texts）。
_TEXT_MAX = {
    "cptcode": 2, "cdepcode": 12, "cpersoncode": 20, "cpaycode": 3, "csccode": 2, "cunitcode": 30,
    "cvenbank": 200, "cvenaccount": 50,
}
_INVOICE_KEYS = frozenset(
    "cpbvcode cpbvbilltype dpbvdate cpbvmemo cptcode cdepcode cpersoncode cunitcode cpaycode cvenbank cvenaccount".split()
)
_INVOICE_RATES = ("ipbvtaxrate", "cexchrate")  # 税率、汇率
_RETURN_KEYS = frozenset({"cwhcode", "ddate", "cmemo", "cdepcode"})
_ARRIVAL_KEYS = _RETURN_KEYS | {"cpersoncode", "cptcode", "cpaycode", "csccode"}
_ARRIVAL_RATES = ("itaxrate", "iexchrate")
_MEMO_MAX = 255


def _lowered(head: dict, texts: frozenset[str], other: Callable[[str], bool]) -> dict[str, object]:
    """字段名单、重复与类型：texts 只收字符串，other 认的键（税率、汇率、自定义项）另收数字。"""
    found: dict[str, object] = {}
    for key, value in head.items():
        low = key.lower()
        if low not in texts and not other(low):
            raise ValueError("不能设置字段 " + key)
        if low in found:
            raise ValueError("字段重复 " + key)
        if low in texts and type(value) is not str:
            raise ValueError(key + " 必须是字符串")
        found[low] = value
    return found


def _check_common(found: dict[str, object], rates: tuple[str, str]) -> None:
    """文本长度、税率（0 到 1000）、汇率（大于 0）和自定义项。"""
    for name, most in _TEXT_MAX.items():
        value = found.get(name)
        if value is not None and (type(value) is not str or len(value.strip()) > most):
            raise ValueError(f"{name} 必须是不超过 {most} 个字符的字符串")
    tax, exch = (found.get(name) for name in rates)
    if tax not in (None, ""):
        rate = number(tax)
        if rate is None or not 0 <= rate < 1000:
            raise ValueError(rates[0] + " 不正确")
    if exch not in (None, ""):
        rate = number(exch)
        if rate is None or rate <= 0:
            raise ValueError(rates[1] + " 必须大于 0")
    check_defines(found)


def invoice_head_key(low: str) -> bool:
    return low in _INVOICE_KEYS or low in _INVOICE_RATES or head_define(low)


def check_invoice_basics(head: dict) -> None:
    """发票号、类型、日期、备注、税率、汇率和自定义项；字段名单由调用方核过。"""
    found = {key.lower(): value for key, value in head.items()}
    code = found.get("cpbvcode")
    if type(code) is not str or not code.strip() or len(code) > 30:
        raise ValueError("cPBVCode 必填，最长 30 个字符")
    if found.get("cpbvbilltype") not in (None, "01", "02", "03"):
        raise ValueError("cPBVBillType 只能是 01、02 或 03")
    day = found.get("dpbvdate")
    if day is not None and not is_day(str(day)):
        raise ValueError("dPBVDate 必须是 yyyy-MM-dd")
    if len(str(found.get("cpbvmemo") or "")) > _MEMO_MAX:
        raise ValueError(f"cPBVMemo 最长 {_MEMO_MAX} 个字符")
    _check_common(found, _INVOICE_RATES)
    if found.get("cpbvbilltype") == "02" and (number(found.get("ipbvtaxrate")) or 0) != 0:
        raise ValueError("普通发票 ipbvtaxrate 必须为 0")


def _invoice_head(head: dict | None, source: str) -> None:
    """参照采购订单另收布尔 red（红字发票）；红字入库单生成的发票由来源决定红蓝。"""
    red_ok = source == PO_SOURCE
    found = _lowered(
        head or {}, _INVOICE_KEYS,
        lambda low: low in _INVOICE_RATES or head_define(low) or (red_ok and low == _RED_KEY),
    )
    if type(found.get(_RED_KEY, False)) is not bool:
        raise ValueError("red 必须是布尔")
    if found.get("cpbvbilltype") == "03":
        raise ValueError("运费发票没有来源单据，请用新增 vouchers/create")
    check_invoice_basics(head or {})


def _priced_line(row: dict, extra: frozenset[str] = frozenset()) -> None:
    for key in row:
        low = key.lower()
        if low not in REF_LINE_KEYS | PRICE_KEYS | {"cbmemo"} | extra and not line_define(low):
            raise RowValueError(key, "不能设置字段 " + key)
    check_line_text(row)


def check_line_text(row: dict) -> None:
    """行备注长度与自定义项取值。"""
    for key, value in row.items():
        if key.lower() == "cbmemo" and len(str(value or "")) > _MEMO_MAX:
            raise RowValueError(key, f"cbmemo 最长 {_MEMO_MAX} 个字符")
    check_defines(row)


def check_invoice(source: str, head: dict | None, lines: list[dict]) -> None:
    """采购发票单张来源：表头 cPBVCode 必填，其余字段可省；行收单价与税率覆盖、cbmemo、cdefine22–37。"""
    _invoice_head(head, source)
    for row in lines:
        _priced_line(row)


def check_rows(sources: list[CoGenSource], check: Callable[[dict], None]) -> None:
    """逐张来源逐行校验：错误的 field 是 sources.<i>.lines.<j>[.<字段>]。"""
    for at, one in enumerate(sources):
        for line, row in enumerate(one.lines):
            check_at(f"sources.{at}.lines.{line}", check, row)


def check_invoice_sources(
    source: str, head: dict | None, sources: list[CoGenSource], row_check: Callable[[dict, set[int]], None]
) -> None:
    """采购发票多来源：来源行在整张发票里不重复。同供应商、币种、汇率、业务类型由桥核对。"""
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    _invoice_head(head, source)
    check_rows(sources, _priced_line)


def check_arrival(head: dict | None, lines: list[dict]) -> None:
    """到货单参照采购订单：行另收仓库 cwhcode 和件数 inum。"""
    check_arrival_head(head)
    for row in lines:
        check_arrival_line(row)


def check_arrival_line(row: dict) -> None:
    _priced_line(row, frozenset({"cwhcode", NUM_KEY}))
    check_num(row)


def check_arrival_head(head: dict | None) -> None:
    found = _lowered(head or {}, _ARRIVAL_KEYS, lambda low: low in _ARRIVAL_RATES or head_define(low))
    _arrival_date(found)
    _check_common(found, _ARRIVAL_RATES)


def check_return(head: dict | None, lines: list[dict]) -> None:
    """采购退货单、到货拒收单。"""
    check_return_head(head)
    for row in lines:
        check_return_line(row)


def check_return_head(head: dict | None) -> None:
    _arrival_date(_lowered(head or {}, _RETURN_KEYS, lambda _low: False))


def check_return_line(row: dict) -> None:
    for key in row:
        if key.lower() not in REF_LINE_KEYS | {NUM_KEY}:
            raise RowValueError(key, "不能设置字段 " + key)
    check_num(row)


def check_num(row: dict) -> None:
    """辅计量件数 inum：给了就要大于 0、不超过 10^12、最多 6 位小数（同桥 PuSrcUnit.CheckNum）。"""
    for key, value in row.items():
        if key.lower() != NUM_KEY or value in (None, ""):
            continue
        num = number(value)
        if num is None or not 0 < num <= _NUM_MAX:
            raise RowValueError(key, "件数必须大于 0 且不超过 1000000000000")
        if round(num, 6) != num:
            raise RowValueError(key, "件数最多 6 位小数")


def _arrival_date(found: dict[str, object]) -> None:
    if "ddate" in found and not is_day(str(found["ddate"])):
        raise ValueError("dDate 必须是 yyyy-MM-dd")
