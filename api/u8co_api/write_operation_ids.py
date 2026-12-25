"""请求 → 它执行的全部写操作编号（见 write_operations）。只有这里认识编号与请求体字段的对应关系。

与桥 WriteOperationIds 同一规则，共用向量 co/client/tests/fixtures/write_operation_vectors.json 与 write_operation_decisions.json。
顺序：先是主操作（合并制单以顶层 type 在前），再是连带写入（write_implied）和预演里先做的应收 / 应付审核。
读不出的部分写成 ?：action、单据类型、来源只认该路由在目录里出现过的值；这样的编号不在目录里，不会放行。
"""

from __future__ import annotations

import re
from collections.abc import Callable
from typing import get_args

from u8co_api.co_gen_source import SOURCES
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_arap_voucher import ARAP_FLAG
from u8co_api.write_class import COMPOSE_ROUTE
from u8co_api.write_implied import WITH_ARAP_UNVERIFY, implied
from u8co_api.write_operations import parts_of

UNKNOWN = "?"
# 一次制单 / 取消制单含多种单据类型时，每种类型的编号带这个后缀，代替单一类型的编号。
MIXED = "+mixed"
# 制单预演先模拟应收 / 应付审核（同桥 ArapVoucherPreAudit.Field）。
PRE_AUDIT = "with_arap_verify"
_PREFIX = "co:"
_VERIFY = "vouchers/verify"
_GENERATE = "vouchers/generate"
_VOUCHER = "arap/voucher"
_MO = "production_order"
_UPDATE = "vouchers/update"
# 生产订单新增、修改：任一行带这些键时按子件编号计，代替整单编号。
_MO_PARTS = ("allocations", "components")
_REF = "$ref"
# 生产订单修改的行上不算写行字段的键。
_MO_OTHER = frozenset(("op", "line_id", "inv_code", *_MO_PARTS, _REF))
_FLAGS = frozenset(get_args(ArapFlag))
_BATCH = re.compile(r"([A-Z]+)[0-9]+")
# 单据类型（档案、侧、模块）取自请求体的哪个字段：先按路由，再按路由的第一段。
_KIND_FIELDS = {
    "vouchers": "type",
    "workflow": "type",
    "archives": "archive",
    "arap": "flag",
    "notes": "flag",
    "openings/arap": "side",
    "openings/post": "module",
    "periods/close": "module",
}
_ACTION_FIELDS = {"notes/process": "op"}
# 按别的路由的编号判定的写路由：旧版审核路由，action 只认 verify / unverify。
_OLD_VERIFY = {"sale-orders/verify": "sale_order", "dispatches/verify": "dispatch"}


def operations_of(action: str, payload: dict) -> tuple[str, ...]:
    """action 是审计动作（co:<路由>）或路由。至少有一个编号，不重复。"""
    route = action.removeprefix(_PREFIX)
    found = _READERS.get(route, _plain)(route, payload)
    for one, body in implied(_PREFIX + route, payload):
        found += operations_of(one, body)
    return tuple(dict.fromkeys(found))


def audits_first(action: str, payload: dict) -> bool:
    """请求在制单前先模拟审核：只有预演（dry_run: true）才能放行。复合写入看各步骤。"""
    route = action.removeprefix(_PREFIX)
    if route == COMPOSE_ROUTE:
        return any(step is not None and audits_first(*step) for step in _steps_of(payload))
    return route == _VOUCHER and payload.get(PRE_AUDIT) is True


def _ident(route: str, action: str = "", kind: str = "", source: str = "") -> str:
    text = f"{route}#{action}" if action else route
    text = f"{text}:{kind}" if kind else text
    return f"{text}<-{source}" if source else text


def _unknown(route: str) -> str:
    return _ident(route, kind=UNKNOWN)


def _pick(value: object, known: frozenset[str]) -> str:
    return value if isinstance(value, str) and value in known else UNKNOWN


def _action(route: str, payload: dict) -> str:
    parts = parts_of(route)
    if parts is None or not parts.actions:
        return ""
    return _pick(payload.get(_ACTION_FIELDS.get(route, "action")), parts.actions)


def _plain(route: str, payload: dict) -> list[str]:
    parts = parts_of(route)
    if parts is None:
        return [_unknown(route)]
    field = _KIND_FIELDS.get(route) or _KIND_FIELDS.get(route.partition("/")[0], "type")
    kind = _pick(payload.get(field), parts.kinds) if parts.kinds else ""
    return [_ident(route, _action(route, payload), kind)]


def _old_verify(route: str, payload: dict) -> list[str]:
    action = _pick(payload.get("action"), frozenset(("verify", "unverify")))
    return [_ident(_VERIFY, action, _OLD_VERIFY[route])]


def _generate(route: str, payload: dict) -> list[str]:
    parts = parts_of(route)
    kind = _pick(payload.get("type"), parts.kinds)
    # 省略 source_type 即该单据类型的缺省来源；写了 null 不算省略。
    default = SOURCES[kind][0] if kind in SOURCES else UNKNOWN
    source = _pick(payload.get("source_type", default), parts.sources)
    return [_ident(route, kind=kind, source=source)]


def _generate_buyer(_route: str, payload: dict) -> list[str]:
    """公司间生成买方单据：在买方账套上参照采购订单生单。"""
    return _generate(_GENERATE, {"type": payload.get("type"), "source_type": "purchase_order"})


def _has_value(head: object) -> bool:
    return isinstance(head, dict) and any(value is not None for value in head.values())


def _structural(row: dict) -> bool:
    """op 不是 update 的行增删订单行，按整单编号算，不看行上还有没有别的字段。"""
    return any(value is not None and value != "update" for key, value in row.items() if key.lower() == "op")


def _with_parts(route: str, payload: dict) -> list[str]:
    found = _plain(route, payload)
    if payload.get("type") != _MO:
        return found
    lines = payload.get("lines")
    rows = [row for row in lines if isinstance(row, dict)] if isinstance(lines, list) else []
    keys = {key.lower() for row in rows for key, value in row.items() if value is not None}
    named = [_ident(route, kind=f"{_MO}+{name}") for name in _MO_PARTS if name in keys]
    fields = keys - _MO_OTHER or _has_value(payload.get("head")) or any(_structural(row) for row in rows)
    if named and route == _UPDATE and fields:
        named = found + named
    # 整行是引用时看不到它带了哪些键。
    return (named or found) + ([_unknown(route)] if _REF in keys else [])


def _voucher_kinds(payload: dict) -> tuple[list[str], bool]:
    """制单、取消制单覆盖的单据类型（顶层 type 在前），以及 type、ids 是否都读得懂。
    顶层 type 可以省略，给了须是单据类型，且在非空的 ids 中出现。"""
    known = frozenset(ARAP_FLAG)
    top, ids = payload.get("type"), payload.get("ids")
    rows = ids if isinstance(ids, list) else []
    listed = [_pick(row.get("type") if isinstance(row, dict) else None, known) for row in rows]
    first = [] if top is None else [_pick(top, known)]
    clear = (ids is None or isinstance(ids, list)) and UNKNOWN not in first + listed
    if first and listed and first[0] not in listed:
        clear = False
    return [kind for kind in dict.fromkeys(first + listed) if kind != UNKNOWN], clear


def _vouchers(route: str, kinds: list[str], clear: bool) -> list[str]:
    mark = MIXED if len(kinds) > 1 else ""
    found = [_ident(route, kind=kind + mark) for kind in kinds]
    return found if found and clear else [*found, _unknown(route)]


def _voucher(route: str, payload: dict) -> list[str]:
    kinds, clear = _voucher_kinds(payload)
    first = payload.get(PRE_AUDIT)
    found = _vouchers(route, kinds, clear and (first is None or isinstance(first, bool)))
    if first is True:
        for kind in kinds or [UNKNOWN]:
            found += operations_of(_VERIFY, {"type": kind, "action": "arap_verify"})
    return found


def _voucher_delete(route: str, payload: dict) -> list[str]:
    kinds, clear = _voucher_kinds(payload)
    flag, unverify = _pick(payload.get("flag"), _FLAGS), payload.get(WITH_ARAP_UNVERIFY)
    clear = clear and (unverify is None or isinstance(unverify, bool))
    if not kinds and clear:
        return [_ident(route, kind=flag)]
    return _vouchers(route, kinds, clear and all(ARAP_FLAG[kind] == flag for kind in kinds))


def _voucher_redo(route: str, payload: dict) -> list[str]:
    kind = _pick(payload.get("type"), frozenset(ARAP_FLAG))
    if kind == UNKNOWN:
        return [_unknown(route)]
    return _vouchers(route, [kind], payload.get("flag") == ARAP_FLAG[kind])


def _writeoff(route: str, payload: dict) -> list[str]:
    receipt = payload.get("receipt")
    kind = receipt.get("type") if isinstance(receipt, dict) else None
    return [_ident(route, kind=_pick(kind, parts_of(route).kinds))]


def _process(route: str, payload: dict) -> list[str]:
    """处理制单、取消处理：类型是处理号开头的字母。"""
    numbers = payload.get("cancel_nos") if route == "arap/process/voucher" else [payload.get("cancel_no")]
    if not isinstance(numbers, list) or not numbers:
        return [_unknown(route)]
    named = [_BATCH.fullmatch(one) if isinstance(one, str) else None for one in numbers]
    known = parts_of(route).kinds
    return [_ident(route, kind=_pick(one.group(1) if one else None, known)) for one in named]


def _close(route: str, payload: dict) -> list[str]:
    through = payload.get("through")
    if through is None or through is False:
        return _plain(route, payload)
    action = _action(route, payload)
    return [_ident(route, action + "+through") if through is True else _ident(route, action, UNKNOWN)]


def _steps_of(payload: dict) -> list[tuple[str, dict] | None]:
    """复合写入的步骤（路由，请求体）；读不懂或不是写路由的为 None。"""
    steps = payload.get("steps")
    found: list[tuple[str, dict] | None] = []
    for step in steps if isinstance(steps, list) else []:
        path = step.get("path") if isinstance(step, dict) else None
        body = step.get("body") if isinstance(step, dict) else None
        ok = isinstance(path, str) and isinstance(body, dict) and path != COMPOSE_ROUTE
        found.append((path, body) if ok and (path in _READERS or parts_of(path) is not None) else None)
    return found


def _compose(route: str, payload: dict) -> list[str]:
    found: list[str] = []
    for step in _steps_of(payload) or [None]:
        found += operations_of(*step) if step is not None else (_unknown(route),)
    return found


_READERS: dict[str, Callable[[str, dict], list[str]]] = {
    **dict.fromkeys(_OLD_VERIFY, _old_verify),
    "intercompany/generate_buyer": _generate_buyer,
    _GENERATE: _generate,
    "vouchers/create": _with_parts,
    _UPDATE: _with_parts,
    _VOUCHER: _voucher,
    "arap/voucher/delete": _voucher_delete,
    "arap/voucher/redo": _voucher_redo,
    "arap/writeoff": _writeoff,
    "arap/process/voucher": _process,
    "arap/process/cancel": _process,
    "periods/close": _close,
    COMPOSE_ROUTE: _compose,
}
