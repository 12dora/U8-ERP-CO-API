"""读取补充字段与列表行版本的只读核对（read_columns）。

read-columns：生产订单、采购订单、采购入库单各取列表首页前几张读取 → 生产订单行带 StartDate / DueDate，采购订单行带
dufts，采购入库行带 rowufts → 列表行的 ufts 不小于读取结果里任何一个行版本（生产订单含子件用料）→ 以 ufts-1 作
changed_since 能列出该单。账套里没有某类单据时跳过它，三类都没有记 N/A。只读，不改账套。
步骤 kind 为 "custom"，sql_name 是操作名（READ_COLUMNS_OPS 并入 ops_run）。
"""

from __future__ import annotations

from co.e2e.casespec.dry_ops import send
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step

_LIST = "/v1/vouchers/list"
_LOAD = "/v1/vouchers/load"
_SAMPLE = 3
# 类型 → (表体必带的键, 表体里十进制行版本键, 表体和子件里十六进制行版本键)
_KINDS = {
    "production_order": (("StartDate", "DueDate"), "", "Ufts"),
    "purchase_order": (("dufts",), "dufts", ""),
    "purchase_in": (("rowufts",), "rowufts", ""),
}


def _ok(env: Env, route: str, body: dict) -> dict:
    status, payload = send(env, route, body)
    if status != 200:
        raise ValueError(f"{route} {body.get('type')} {status} {payload.get('code')} {payload.get('message')}"[:200])
    return payload


def _cell(row: dict, name: str) -> str:
    for key, value in row.items():
        if key.lower() == name.lower():
            return "" if value is None else str(value).strip()
    return ""


def _versions(payload: dict, decimal: str, hexed: str) -> list[int]:
    rows = list(payload.get("lines") or [])
    if hexed:
        rows += list(payload.get("allocations") or [])
    found = []
    for row in rows:
        if decimal and _cell(row, decimal):
            found.append(int(_cell(row, decimal)))
        if hexed and _cell(row, hexed):
            found.append(int(_cell(row, hexed), 16))
    return found


def _since_problem(env: Env, kind: str, doc: int, ufts: int) -> str:
    body = {"type": kind, "after": doc - 1, "limit": 1, "changed_since": str(ufts - 1)}
    ids = [item.get("id") for item in _ok(env, _LIST, body).get("items") or []]
    return "" if ids == [doc] else f"{kind} {doc} 以 changed_since={ufts - 1} 没有列出（得到 {ids}）"


def _doc_problem(env: Env, kind: str, row: dict) -> str:
    keys, decimal, hexed = _KINDS[kind]
    doc, ufts = int(row["id"]), int(row["ufts"])
    payload = _ok(env, _LOAD, {"type": kind, "id": doc})
    lines = payload.get("lines")
    if not isinstance(lines, list) or not lines:
        return f"{kind} {doc} 没有表体"
    missing = [key for key in keys if any(not _cell(line, key) for line in lines)]
    if missing:
        return f"{kind} {doc} 表体缺 {','.join(missing)}"
    newest = max(_versions(payload, decimal, hexed), default=0)
    if newest > ufts:
        return f"{kind} {doc} 列表 ufts {ufts} 小于读取结果里的行版本 {newest}"
    return _since_problem(env, kind, doc, ufts)


def read_columns(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    seen = []
    for kind in _KINDS:
        rows = _ok(env, _LIST, {"type": kind, "limit": _SAMPLE}).get("items") or []
        for row in rows:
            problem = _doc_problem(env, kind, row)
            if problem:
                return "FAIL", problem
        if rows:
            seen.append(f"{kind} {len(rows)} 张")
    if not seen:
        return "N/A", "本账套没有生产订单、采购订单和采购入库单"
    return "PASS", "；".join(seen) + "：补充字段在，列表行版本覆盖读取结果"


READ_COLUMNS_OPS = {"read_columns": read_columns}


def read_columns_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="read_columns", id_from="none")
    title = "生产订单、采购订单、采购入库单的读取补充字段和列表行版本"
    tags = frozenset("list:" + kind for kind in _KINDS)
    return [CaseSpec("read-columns", title, (), (step,), True, optional=True, tags=tags, routes=(_LIST, _LOAD))]
