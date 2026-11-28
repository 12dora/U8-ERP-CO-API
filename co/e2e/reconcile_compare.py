"""对账的纯计算：取我们的合计、按列名候选取 U8 的合计、容差比较、行键差异和结论。不连网络。

结论：pass 全部可比项相等且只读证明通过；fail 有不相等的项或只读证明没通过；unmapped 没有不相等的项、
但有合计或行键找不到 U8 列（报告列出，由维护者补映射）；error 取数出错（另由调用方给出）。
"""

from __future__ import annotations

import math
from typing import Any

from co.e2e.reconcile_model import COUNT, COUNT_EQUAL, DIGITS, TOLERANCE, Pair, Total

DIFF_LIMIT = 20
PASS = "pass"
FAIL = "fail"
UNMAPPED = "unmapped"
ERROR = "error"
SKIPPED = "skipped"


def to_number(value: object) -> float | None:
    if isinstance(value, bool) or value is None:
        return None
    if isinstance(value, (int, float)):
        return float(value) if math.isfinite(float(value)) else None
    if isinstance(value, str):
        text = value.strip().replace(",", "")
        if not text:
            return None
        try:
            number = float(text)
        except ValueError:
            return None
        return number if math.isfinite(number) else None
    return None


def column_index(columns: list[dict], candidates: tuple[str, ...]) -> int | None:
    """候选依次按列名、再按列标题（不分大小写）匹配，返回第一个命中的列序号。"""
    names = [str(col.get("name") or "") for col in columns]
    captions = [str(col.get("caption") or "") for col in columns]
    for candidate in candidates:
        for pool in (names, captions):
            for index, text in enumerate(pool):
                if text and text.lower() == candidate.lower():
                    return index
    return None


def _path(doc: object, dotted: str) -> object:
    current = doc
    for part in dotted.split("."):
        if not isinstance(current, dict) or part not in current:
            return None
        current = current[part]
    return current


def our_value(first: dict, items: list[dict], spec: str) -> float | None:
    """spec：count 行数；sum:x 全部行的 x 之和；last:x 最后一行的 x；其他为首页的点分路径。"""
    if spec == "count":
        return float(len(items))
    if spec.startswith("sum:"):
        key = spec[4:]
        values = [to_number(item.get(key)) for item in items if isinstance(item, dict)]
        return math.fsum(v for v in values if v is not None)
    if spec.startswith("last:"):
        return to_number(items[-1].get(spec[5:])) if items else None
    return to_number(_path(first, spec))


def u8_value(columns: list[dict], rows: list[list], total: Total) -> tuple[float | None, str | None]:
    """U8 侧的合计和所用列名；count 为行数。找不到列时返回 (None, None)。每个值先按种类舍入再相加。"""
    if total.kind == COUNT:
        return float(len(rows)), "(rows)"
    index = column_index(columns, total.u8)
    if index is None:
        return None, None
    name = str(columns[index].get("name") or "")
    digits = DIGITS.get(total.kind, 6)
    values = [to_number(row[index]) for row in rows if index < len(row)]
    if total.agg == "last":
        present = [v for v in values if v is not None]
        return (round(present[-1], digits) if present else None), name
    return math.fsum(round(v, digits) for v in values if v is not None), name


def compare_total(total: Total, ours: float | None, u8: float | None, column: str | None) -> dict:
    out: dict[str, Any] = {"name": total.name, "kind": total.kind, "ours": ours, "u8": u8, "column": column}
    if column is None:
        out["status"] = UNMAPPED
        return out
    if ours is None or u8 is None:
        out["status"] = UNMAPPED if ours is None else FAIL
        return out
    raw = ours - u8
    out["diff"] = round(raw, DIGITS.get(total.kind, 6))
    out["status"] = PASS if abs(raw) <= TOLERANCE.get(total.kind, 0.0) + 1e-9 else FAIL
    return out


def _key_text(value: object) -> str:
    number = to_number(value) if not isinstance(value, str) else None
    if number is not None and number.is_integer():
        return str(int(number))
    if isinstance(value, float) and value.is_integer():
        return str(int(value))
    return "" if value is None else str(value).strip()


def _key_indexes(pair: Pair, columns: list[dict]) -> list[int] | None:
    indexes = [column_index(columns, cands) for cands in pair.u8_keys]
    if len(indexes) != len(pair.keys) or None in indexes:
        return None
    return [index for index in indexes if index is not None]


def _row_key(row: list, indexes: list[int]) -> tuple[str, ...]:
    return tuple(_key_text(row[i]) if i < len(row) else "" for i in indexes)


def key_diff(pair: Pair, items: list[dict], columns: list[dict], rows: list[list]) -> dict:
    """按行键比较两边的集合。行键列找不到时 unmapped；差异只列前 DIFF_LIMIT 个。"""
    if not pair.keys:
        return {"status": "skipped"}
    indexes = _key_indexes(pair, columns)
    if indexes is None:
        return {"status": UNMAPPED, "keys": list(pair.keys)}
    ours = {tuple(_key_text(item.get(key)) for key in pair.keys) for item in items}
    theirs = {_row_key(row, indexes) for row in rows}
    only_ours = sorted(ours - theirs)
    only_u8 = sorted(theirs - ours)
    return {
        "status": FAIL if only_ours or only_u8 else PASS,
        "keys": list(pair.keys),
        "only_ours_count": len(only_ours),
        "only_u8_count": len(only_u8),
        "only_ours": [list(key) for key in only_ours[:DIFF_LIMIT]],
        "only_u8": [list(key) for key in only_u8[:DIFF_LIMIT]],
    }


def skip_rows(pair: Pair, columns: list[dict], rows: list[list]) -> list[list]:
    """去掉 u8_skip 指定的汇总行。"""
    kept = rows
    for candidates, values in pair.u8_skip:
        index = column_index(columns, candidates)
        if index is None:
            continue
        wanted = {value.strip() for value in values}
        kept = [row for row in kept if not (index < len(row) and str(row[index] or "").strip() in wanted)]
    return kept


def window_rows(pair: Pair, columns: list[dict], rows: list[list], first: str, last: str) -> tuple[list[list], bool]:
    """u8_window：只留日期列在 [first, last] 内的行。返回 (行, 是否找到日期列)。"""
    if not pair.u8_window:
        return rows, True
    index = column_index(columns, pair.u8_window)
    if index is None:
        return rows, False
    kept = [row for row in rows if index < len(row) and first <= str(row[index] or "")[:10] <= last]
    return kept, True


def count_check(pair: Pair, ours: int, u8: int) -> dict:
    if pair.count != COUNT_EQUAL:
        return {"mode": pair.count, "ours": ours, "u8": u8, "status": "info", "grain": pair.grain}
    return {"mode": pair.count, "ours": ours, "u8": u8, "status": PASS if ours == u8 else FAIL, "grain": pair.grain}


def readonly_status(check: object) -> dict:
    if not isinstance(check, dict):
        return {"ok": None, "status": FAIL, "reason": "桥没有返回只读证明（readonly_check）"}
    ok = check.get("ok") is True
    out = {key: check.get(key) for key in (
        "dbts_before", "dbts_after", "updates_before", "updates_after", "new_tables_before", "new_tables_after")}
    out["ok"] = ok
    out["status"] = PASS if ok else FAIL
    return out


def verdict(parts: list[str]) -> str:
    if FAIL in parts:
        return FAIL
    if UNMAPPED in parts:
        return UNMAPPED
    return PASS


def evaluate(pair: Pair, ours: dict, u8: dict) -> dict:
    """ours：{first, items}；u8：{columns, rows, readonly_check, first, last}。返回该配对的比较结果（不含计时）。"""
    columns = u8["columns"]
    rows, window_found = window_rows(pair, columns, skip_rows(pair, columns, u8["rows"]), u8["first"], u8["last"])
    items = ours["items"]
    totals = []
    for total in pair.totals:
        theirs, column = u8_value(columns, rows, total)
        totals.append(compare_total(total, our_value(ours["first"], items, total.ours), theirs, column))
    count = count_check(pair, len(items), len(rows))
    keys = key_diff(pair, items, columns, rows)
    if pair.count != COUNT_EQUAL and keys["status"] == FAIL:
        # 粒度不同的配对：行键差异只记录，不判失败（同行数）。
        keys["status"] = "info"
    readonly = readonly_status(u8.get("readonly_check"))
    parts = [t["status"] for t in totals] + [count["status"], keys["status"], readonly["status"]]
    if not window_found:
        parts.append(UNMAPPED)
    if not any(t["status"] != UNMAPPED for t in totals if t["kind"] != COUNT):
        parts.append(UNMAPPED)
    return {
        "status": verdict(parts), "count": count, "totals": totals, "keys": keys, "readonly": readonly,
        "u8_rows_raw": len(u8["rows"]), "u8_rows_compared": len(rows), "window_found": window_found,
    }
