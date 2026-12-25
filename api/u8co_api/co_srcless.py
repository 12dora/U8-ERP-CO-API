"""无来源新增（/v1/co/vouchers/create）：发货单、退货单、先开票销售发票、到货单、采购退货单、采购发票、材料出库单、产成品入库单。
与桥 SrcLessReq 一致。

账套打开「普通销售必有订单」（SA.bMustSO_ptxs）、「普通业务必有订单」（PU.bPTHavePO）或「领料必有订单」
（ST.ballowAddnewVouch）时，桥在登录后返回 409 state_mismatch（退货单、红字发票不受 SA.bMustSO_ptxs 约束），
这里只做字段名单、必填和数量的校验。
采购退货单（红字到货单）不受 PU.bPTHavePO 约束，名单同到货单，数量传正数（桥写负数）。
销售发票表头 red=true 为红字先开票（数量传正数，桥写负数）。
采购发票表头 red=true 为红字，同样不受 PU.bPTHavePO 约束；字段规则与参照生单共用 co_gen_purchase。
"""

from __future__ import annotations

import math
import re
from decimal import Decimal

from u8co_api.co_gen_defines import head_define, line_define
from u8co_api.co_gen_mfg import check_red
from u8co_api.co_pu_invoice_fee import (
    TAX_KIND_KEY,
    check_fee_head_rate,
    check_fee_line,
    check_tax_kind,
    quantity_optional,
)
from u8co_api.co_gen_purchase import check_invoice_basics, check_line_text, check_num, invoice_head_key
from u8co_api.co_gen_source import STOCK_PROJECT_KEYS
from u8co_api.co_models_mo import check_qty_bounds

SRCLESS_CREATE = ("dispatch", "sale_return", "sale_invoice", "arrival", "purchase_return", "material_out", "product_in", "purchase_invoice")
# 销售名单：发货单、退货单（红字发货单，数量传正数，桥写成负数）、先开票销售发票。
_SA_KINDS = ("dispatch", "sale_return", "sale_invoice")
_SA_HEAD = frozenset(
    "ccuscode cstcode cdepcode cpersoncode cexch_name iexchrate itaxrate ddate cmemo cshipaddress csccode cpaycode".split()
)
_SA_LINE = frozenset(
    "cwhcode cinvcode iquantity inum cunitid iquotedprice iunitprice itaxunitprice itaxrate kl kl2 cbatch cmemo".split()
)
_PU_KINDS = ("arrival", "purchase_return")
_PU_HEAD = frozenset("cvencode cdepcode cpersoncode cptcode ddate cmemo".split())
_PU_LINE = frozenset("cwhcode cinvcode iquantity inum cunitid ioricost ioritaxcost itaxrate".split())
_PI_KIND = "purchase_invoice"
_PI_LINE = frozenset("cinvcode ipbvquantity ioricost ioritaxcost iorisum itaxrate cbmemo".split())
# 材料出库、产成品入库：red=true 是退料、退回，数量传正数，桥写负数。
_ST_HEAD = frozenset("cwhcode crdcode ddate cmemo cdepcode cpersoncode red".split())
# 行另可带货位 cposition：仓库启用货位管理时必填、须为该仓库的末级货位，未启用时不能填（桥核对）；
# 另可带项目 STOCK_PROJECT_KEYS；保质期存货的 dmadedate、dvdate 只用于指明批号的哪一组日期。
_ST_LINE = frozenset("cinvcode iquantity cbatch cposition cbmemo dmadedate dvdate".split()) | STOCK_PROJECT_KEYS
_REQUIRED_HEAD = {
    "dispatch": ("ccuscode", "cstcode"),
    "sale_return": ("ccuscode", "cstcode"),
    "sale_invoice": ("ccuscode", "cstcode"),
    "arrival": ("cvencode",),
    "purchase_return": ("cvencode",),
    "material_out": ("cwhcode",),
    "product_in": ("cwhcode",),
    _PI_KIND: ("cvencode", "cpbvcode"),
}
_DATE = re.compile(r"\d{4}-\d{2}-\d{2}")


def _span(key: str, prefix: str, low: int, high: int) -> bool:
    tail = key[len(prefix) :]
    if not key.startswith(prefix) or not tail.isdigit() or tail != str(int(tail)):
        return False
    return low <= int(tail) <= high


def head_allowed(kind: str, key: str) -> bool:
    if kind in _SA_KINDS:
        return key in _SA_HEAD or head_define(key) or (kind == "sale_invoice" and key in ("cvouchtype", "red"))
    if kind in _PU_KINDS:
        return key in _PU_HEAD
    if kind == _PI_KIND:
        return key in ("cvencode", "cexch_name", "red", TAX_KIND_KEY) or invoice_head_key(key)
    return key in _ST_HEAD or head_define(key)


def line_allowed(kind: str, key: str) -> bool:
    if kind in _SA_KINDS:
        return key in _SA_LINE or _span(key, "cfree", 1, 10) or line_define(key)
    if kind in _PU_KINDS:
        return key in _PU_LINE or _span(key, "cfree", 1, 10)
    if kind == _PI_KIND:
        return key in _PI_LINE or line_define(key)
    return key in _ST_LINE


def _text(row: dict, name: str) -> str:
    for key, value in row.items():
        if key.lower() == name:
            return "" if value is None else str(value).strip()
    return ""


def _check_side(kind: str, row: dict, head: bool) -> None:
    seen: set[str] = set()
    for key in row:
        low = key.lower()
        if not (head_allowed(kind, low) if head else line_allowed(kind, low)):
            raise ValueError("不能设置字段 " + key)
        if low in seen:
            raise ValueError("字段重复 " + key)
        seen.add(low)


def _qty_key(kind: str) -> str:
    return "ipbvquantity" if kind == _PI_KIND else "iquantity"


def _quantity(row: dict, name: str) -> None:
    raw = next((value for key, value in row.items() if key.lower() == name), None)
    try:
        number = float(raw) if type(raw) in (int, float, str) and raw != "" else 0.0
    except ValueError:
        number = 0.0
    # 与桥 SrcLessReq.Qty 一致：可写成数字字符串；不是有限数按超出范围拒绝。
    check_qty_bounds(Decimal(number if math.isfinite(number) else 0), raw, name)


def _required_line(kind: str) -> tuple[str, ...]:
    if kind in _SA_KINDS:
        return ("cwhcode", "cinvcode", "iquantity")
    return ("cinvcode", _qty_key(kind))


def _check_head(kind: str, head: dict) -> None:
    _check_side(kind, head, True)
    for name in _REQUIRED_HEAD[kind]:
        if not _text(head, name):
            raise ValueError("必须填写 " + name)
    day = _text(head, "ddate")
    if day and _DATE.fullmatch(day) is None:
        raise ValueError("ddate 必须是 yyyy-MM-dd")
    check_red(head)
    if kind == "sale_invoice" and _text(head, "cvouchtype") not in ("", "26", "27"):
        raise ValueError("cvouchtype 只能是 26 或 27")
    if kind == _PI_KIND:
        _check_invoice_head(head)


def _check_invoice_head(head: dict) -> None:
    if type(next((value for key, value in head.items() if key.lower() == "red"), False)) is not bool:
        raise ValueError("red 必须是布尔")
    check_invoice_basics(head)
    check_tax_kind(head)
    check_fee_head_rate(head)


def check_srcless_create(kind: str, head: dict, lines: list[dict]) -> None:
    """表头、表体字段名单、必填、数量（大于 0）。"""
    if kind not in SRCLESS_CREATE:
        return
    _check_head(kind, head)
    for row in lines:
        _check_side(kind, row, False)
        bare = kind == _PI_KIND and quantity_optional(head, row)
        for name in ("cinvcode",) if bare else _required_line(kind):
            if not _text(row, name):
                raise ValueError("明细必须填写 " + name)
        if not bare:
            _quantity(row, _qty_key(kind))
        if kind in _PU_KINDS:
            check_num(row)
        if kind == _PI_KIND:
            check_line_text(row)
            check_fee_line(head, row)
