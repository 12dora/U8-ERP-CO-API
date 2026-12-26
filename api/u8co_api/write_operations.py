"""写操作目录：每个写操作编号由 U8 组件还是 SQL 完成、有没有真实执行过的回归用例。

数据是 write_operations.json，与桥 co/bridge/res/write-operations.json 逐字节相同（tests/test_write_operations.py 核对），随包发布。
编号是 <路由>[#<action>][:<单据类型、档案或应收应付侧>][<-<来源>]，由 write_operation_ids 从请求得出。
"""

from __future__ import annotations

import functools
import json
import re
from dataclasses import dataclass
from pathlib import Path

CATALOG_FILE = "write_operations.json"
_BY = ("u8", "sql")
_ID = re.compile(r"(?P<route>[^#:<]+)(?:#(?P<action>[^:<]+))?(?::(?P<kind>[^:<]+))?(?:<-(?P<source>.+))?")


@dataclass(frozen=True)
class Parts:
    """一条路由的编号里出现过的 action、单据类型（或档案、侧）和来源；不含 + 后缀。"""

    actions: frozenset[str]
    kinds: frozenset[str]
    sources: frozenset[str]


@functools.cache
def _catalog() -> dict:
    return json.loads((Path(__file__).resolve().parent / CATALOG_FILE).read_text(encoding="utf-8"))


def type_labels() -> dict[str, str]:
    """单据类型和路由族的中文名称（目录的 labels 段，与桥同一份），按目录里的顺序。"""
    return _catalog()["labels"]["types"]


def op_labels() -> dict[str, str]:
    """写入策略操作词的中文名称。"""
    return _catalog()["labels"]["ops"]


def type_label(type_: str) -> str:
    return "全部单据与业务" if type_ == "*" else type_labels().get(type_, type_)


def op_label(op: str) -> str:
    return "全部操作" if op == "*" else op_labels().get(op, op)


@functools.cache
def _rows() -> dict[str, dict]:
    raw = _catalog()
    rows = {row["id"]: row for row in raw["operations"]}
    if len(rows) != len(raw["operations"]):
        raise ValueError(f"{CATALOG_FILE} 有重复的 id")
    for ident, row in rows.items():
        if _ID.fullmatch(ident) is None or row["by"] not in _BY or not isinstance(row["cases"], list):
            raise ValueError(f"{CATALOG_FILE} 的 {ident} 无效")
    return rows


@functools.cache
def _routes() -> dict[str, Parts]:
    found: dict[str, dict[str, set[str]]] = {}
    for ident in _rows():
        named = _ID.fullmatch(ident).groupdict()
        sets = found.setdefault(named["route"], {"action": set(), "kind": set(), "source": set()})
        for key, values in sets.items():
            if named[key]:
                values.add(named[key].partition("+")[0])
    return {
        route: Parts(frozenset(sets["action"]), frozenset(sets["kind"]), frozenset(sets["source"]))
        for route, sets in found.items()
    }


def parts_of(route: str) -> Parts | None:
    """目录里没有的路由为 None。"""
    return _routes().get(route)


def shapes() -> set[tuple[str, str, str]]:
    """目录里出现过的（路由, action, 单据类型），不含 + 后缀；没有的部分为空串。"""
    found = set()
    for ident in _rows():
        named = _ID.fullmatch(ident).groupdict()
        found.add((named["route"], *((named[key] or "").partition("+")[0] for key in ("action", "kind"))))
    return found


def closed_reason(ident: str) -> str | None:
    """该编号不能在只读账套上开放的原因；可以开放时为 None。
    可开放：由 U8 组件完成且有真实用例，或目录标了 kept（原有配置已能开放）。"""
    row = _rows().get(ident)
    if row is None:
        return "写操作目录里没有这个编号"
    if row.get("kept") is True:
        return None
    if row["by"] != "u8":
        return "由 SQL 写入，不是 U8 组件"
    return None if row["cases"] else "没有真实执行过的回归用例"
