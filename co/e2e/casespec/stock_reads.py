"""库存增量读取用例：现存量 changed_since、货位流水 stock/position_moves 和读取里的 positions。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（STOCK_READ_OPS 并入 ops_run）。账套没有货位记录时记 N/A。
"""

from __future__ import annotations

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask

LIMIT = 500
_CUR = "/v1/stock/current"
_MOVES = "/v1/stock/position_moves"
_LOAD = "/v1/vouchers/load"


def _items(payload: dict) -> list[dict]:
    rows = payload.get("items")
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise ValueError("items 不是对象列表")
    return rows


def _number(value: object) -> int:
    text = str(value or "")
    if not text.isdigit():
        raise ValueError("watermark / ufts 不是数字串")
    return int(text)


def _newer(rows: list[dict], mark: int) -> bool:
    return all(_number(row.get("ufts")) > mark for row in rows)


def stock_since(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    first = _items(_ask(env, _CUR, {"limit": LIMIT}))
    if not first:
        return "N/A", "本账套没有现存量"
    mark = max(_number(row.get("ufts")) for row in first) - 1
    rows = _items(_ask(env, _CUR, {"changed_since": str(mark), "limit": LIMIT}))
    if not rows or not _newer(rows, mark):
        return "FAIL", "变更结果为空，或有水位之前的行"
    watermark = _number(_ask(env, _CUR, {"limit": 1}).get("watermark"))
    later = _items(_ask(env, _CUR, {"changed_since": str(watermark), "limit": LIMIT}))
    if not _newer(later, watermark):
        return "FAIL", "按 watermark 增量返回了旧行"
    return "PASS", f"{len(rows)} 行"


def _load_problem(env: Env, move: dict) -> str:
    """货位记录在读取结果里：同一行的 positions 含这个货位。货位调整单按单据字段给货位，不核对。"""
    if move.get("doc_type") in (None, "position_adjust"):
        return ""
    loaded = _ask(env, _LOAD, {"type": move["doc_type"], "id": _number(move["doc_id"])})
    for line in loaded.get("lines") or []:
        key = next((value for name, value in line.items() if name.lower() == "autoid"), None)
        if str(key) == str(move["line_id"]):
            found = [item.get("cposcode") for item in line.get("positions") or []]
            return "" if move["position"] in found else "读取结果的 positions 缺货位 " + str(move["position"])
    return "" if loaded.get("lines_truncated") else "读取结果里没有该表体行"


def stock_moves(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    payload = _ask(env, _MOVES, {"limit": LIMIT})
    rows = _items(payload)
    if not rows:
        return "N/A", "本账套没有货位记录"
    ids = [row.get("id") for row in rows]
    if ids != sorted(set(ids)) or _number(payload.get("watermark")) <= 0:
        return "FAIL", "id 未按升序且唯一，或 watermark 不对"
    move = next((row for row in rows if row.get("doc_type") not in (None, "position_adjust")), rows[0])
    mark = _number(move.get("ufts")) - 1
    changed = _items(_ask(env, _MOVES, {"changed_since": str(mark), "limit": LIMIT}))
    if not changed or not _newer(changed, mark):
        return "FAIL", "变更结果为空，或有水位之前的记录"
    body = {"doc_type": move.get("doc_type"), "doc_id": _number(move.get("doc_id")), "limit": LIMIT}
    same = _items(_ask(env, _MOVES, body))
    if move.get("id") not in [row.get("id") for row in same] or any(row["doc_id"] != move["doc_id"] for row in same):
        return "FAIL", "按单据过滤的结果不对"
    problem = _load_problem(env, move)
    return ("FAIL", problem) if problem else ("PASS", f"{len(rows)} 条")


STOCK_READ_OPS = {"stock_since": stock_since, "stock_moves": stock_moves}

_CASES = (
    ("stock-current-since", "现存量按变更水位读取", "stock_since", (_CUR,)),
    ("stock-position-moves", "货位流水：增量、按单据过滤、读取里的 positions", "stock_moves", (_MOVES, _LOAD)),
)


def stock_read_cases() -> list[CaseSpec]:
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, routes=routes)
        for name, title, op, routes in _CASES
    ]
