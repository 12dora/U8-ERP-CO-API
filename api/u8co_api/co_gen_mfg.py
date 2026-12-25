"""材料出库、产成品入库参照生单的行数、红字（表头 red）与替代料（行 cinvcode、free1–free10）校验，以及修改时的行数量范围。与桥 MfgReq 一致。"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal, InvalidOperation
from typing import TYPE_CHECKING

from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.co_models_bom_subs import FREE_KEYS, check_free
from u8co_api.co_models_gen_row import RowValueError, check_at, distinct_keys
from u8co_api.co_models_mo import check_qty_bounds
from u8co_api.errors import FieldValueError

if TYPE_CHECKING:
    from u8co_api.co_gen_sources import CoGenSource

MFG_KINDS = ("material_out", "product_in")
# 一张产品检验单的最多行数（合并检验一个来源一行；非合并检验只能 1 行，由桥按检验单判断）。与桥 MfgReq.CheckLinesMax 一致。
PRODUCT_CHECK_LINES = 20
# 表头可带 red（红字，数量传正数）的（目标, 来源）。
_RED = frozenset(
    {("material_out", "production_order"), ("product_in", "production_order"), ("product_in", "qm_product_check")}
)
# 表头可带 biscomplement（true 为补料）的（目标, 来源）。
_SUPPLEMENT = frozenset({("material_out", "production_order")})
# 行上可带 cinvcode、free1–free10（子件的替代料及其自由项）的（目标, 来源）。
_SUBSTITUTE = frozenset({("material_out", "production_order")})
_SUBSTITUTE_KEYS = frozenset({"cinvcode", *FREE_KEYS})


def check_red(head: dict | None, allowed: bool = True) -> bool:
    """表头 red 只能是布尔；收 red 的表头字段名不分大小写只能给一次（与桥 StockCo.RedHead 一致）；返回是否红字。"""
    found = [(key, value) for key, value in (head or {}).items() if key.lower() == "red"]
    if found and not allowed:
        raise ValueError("不能设置字段 " + found[0][0])
    if any(type(value) is not bool for _, value in found):
        raise ValueError("red 必须是布尔")
    check_at("head", distinct_keys, head or {})
    return any(value for _, value in found)


def _check_head(kind: str, source: str, head: dict | None) -> None:
    check_red(head, (kind, source) in _RED)
    for key, value in (head or {}).items():
        if key.lower() != "biscomplement":
            continue
        if (kind, source) not in _SUPPLEMENT:
            raise ValueError("不能设置字段 " + key)
        if type(value) is not bool:
            raise ValueError("biscomplement 必须是布尔")


def _check_count(kind: str, source: str, lines: list[dict]) -> None:
    if (kind, source) == ("product_in", "qm_product_check") and len(lines) > PRODUCT_CHECK_LINES:
        raise ValueError(f"参照产品检验单的产成品入库表体须为 1 到 {PRODUCT_CHECK_LINES} 行")
    if not 1 <= len(lines) <= VOUCHER_LINES_MAX:
        raise ValueError(f"明细必须是 1 到 {VOUCHER_LINES_MAX} 行")


def _check_free(name: str, value: object) -> None:
    try:
        check_free({name: value})
    except ValueError as exc:
        raise RowValueError(name, str(exc)) from exc


def _check_row(kind: str, source: str, row: dict) -> None:
    names = [key for key in row if key.lower() in _SUBSTITUTE_KEYS]
    if not names:
        return
    if (kind, source) not in _SUBSTITUTE:
        raise RowValueError(names[0], "不能设置字段 " + names[0].lower())
    frees = [name for name in names if name.lower() != "cinvcode"]
    for name in frees:
        _check_free(name, row[name])
    if frees and not any(str(row[name]).strip() for name in names if name not in frees):
        raise RowValueError("cinvcode", "给出自由项时必须同时给出 cinvcode")


def check_mfg_gen(kind: str, source: str, head: dict | None, lines: list[dict]) -> None:
    """一张来源的行数、红字与替代料。"""
    _check_head(kind, source, head)
    _check_count(kind, source, lines)
    for at, row in enumerate(lines):
        check_at(f"lines.{at}", lambda one: _check_row(kind, source, one), row)


def mfg_sources(kind: str) -> Callable[..., None]:
    """多来源（sources）的校验：每张来源各按单张规则，行主键只要求在一张来源里不重复。错误的 field 带来源和行的位置。"""

    def check(source: str, head: dict | None, sources: list[CoGenSource], row_check: Callable[[dict, set[int]], None]) -> None:
        _check_head(kind, source, head)
        for at, one in enumerate(sources):
            seen: set[int] = set()
            for line, row in enumerate(one.lines):
                path = f"sources.{at}.lines.{line}"
                check_at(path, lambda item, used=seen: row_check(item, used), row)
                check_at(path, lambda item: _check_row(kind, source, item), row)
            try:
                _check_count(kind, source, one.lines)
            except ValueError as exc:
                raise FieldValueError(f"sources.{at}.lines", str(exc)) from exc

    return check


def _update_qty(row: dict) -> None:
    # 送了数量才核对；不是数的由桥拒绝。
    name, raw = next(((key, value) for key, value in row.items() if key.lower() == "iquantity"), ("", None))
    if type(raw) not in (int, float, str):
        return
    try:
        qty = Decimal(str(raw).strip())
    except InvalidOperation:
        return
    if not qty.is_finite():
        return
    try:
        check_qty_bounds(qty, qty, name)
    except ValueError as exc:
        raise RowValueError(name, str(exc)) from exc


def check_mfg_update(kind: str, lines: list[dict]) -> None:
    """修改材料出库、产成品入库的行数量：大于 0、不超过 10^12、最多 6 位小数，与生单同一范围（桥 MfgReq.RequireEditQty）。"""
    if kind not in MFG_KINDS:
        return
    for at, row in enumerate(lines):
        check_at(f"lines.{at}", _update_qty, row)
