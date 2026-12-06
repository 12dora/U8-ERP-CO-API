"""mgmt/ops 各段的整理与合并：shape_section 把一个账套某一段的桥响应整理成输出，merge_section 把各账套的同一段相加。

计数、数量、金额按账套相加，百分比用相加后的分子分母重算（分母为 0 或金额被字段权限置空时为 null）。
库存、在手订单的金额被置空（null）的账套，含它的合计也是 null。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from typing import Any

from u8co_api.co_mgmt_core import MASKED, ZERO, dec, madd, mdec, ratio

TOP = 10
# 只有一次桥读取的段，其输出就是那一部分（part 名固定为 main）；其余段的输出是 {part: 内容}。
MAIN = "main"
PARTS: dict[str, tuple[str, ...]] = {
    "inventory": (MAIN,),
    "production": ("output", "mo"),
    "quality": ("incoming", "product"),
    "purchase_delivery": (MAIN,),
    "sales_delivery": (MAIN,),
    "backlog": (MAIN,),
}
_IDLE_FIELDS = ("inv_code", "inv_name", "unit", "qty", "age_days", "last_in", "last_out", "amount")
_CUSTOMER_FIELDS = ("customer_code", "customer_name", "lines", "open_qty", "open_amount", "overdue_lines", "earliest_due")
_QUALITY_COUNTS = ("docs", "pass_docs", "fail_docs", "undecided_docs", "concession_docs")
_QUALITY_QTY = ("qty", "reg_qty", "con_qty", "dis_qty")
_PURCHASE = (("lines", "arrived_lines", "on_time", "late", "open_overdue", "not_due"), (), (("on_time_pct", "on_time", "arrived_lines"),))
_SALES = (
    ("lines", "shipped_lines", "on_time", "late", "in_full_on_time", "open_overdue", "not_due"),
    ("no_due_date",),
    (("on_time_pct", "on_time", "shipped_lines"), ("otif_pct", "in_full_on_time", "shipped_lines")),
)


def _block(found: dict, key: str) -> dict:
    value = found.get(key)
    return value if isinstance(value, dict) else {}


def _rows(found: dict, key: str = "items") -> list[dict]:
    return [row for row in found.get(key) or [] if isinstance(row, dict)]


def _count(value: object) -> int:
    return int(dec(value))


def _counts(source: dict, keys: tuple[str, ...]) -> dict[str, int]:
    return {key: _count(source.get(key)) for key in keys}


def _qtys(blocks: list[dict], keys: tuple[str, ...]) -> dict[str, Decimal]:
    return {key: sum((dec(block.get(key)) for block in blocks), ZERO) for key in keys}


def _sum_counts(blocks: list[dict], keys: tuple[str, ...]) -> dict[str, int]:
    return {key: sum(_count(block.get(key)) for block in blocks) for key in keys}


def _pct(numerator: Decimal | None, denominator: Decimal | None) -> float | None:
    if numerator is None or denominator is None:
        return None
    return ratio(numerator, denominator)


def _pick(row: dict, fields: tuple[str, ...]) -> dict[str, Any]:
    return {field: row.get(field) for field in fields}


def _amount_order(row: dict) -> tuple[bool, Decimal]:
    amount = mdec(row, "amount")
    return amount is None, -(amount if amount is not None else ZERO)


# ---------- 库存 ----------


def shape_inventory(found: dict) -> dict:
    hidden = "amount" in (found.get(MASKED) or [])
    total, idle = _block(found, "total"), _block(found, "idle_total")
    total_amount = None if hidden else mdec(total, "amount")
    idle_amount = None if hidden else mdec(idle, "amount")
    buckets = [
        {
            "from_days": row.get("from_days"),
            "to_days": row.get("to_days"),
            "items": _count(row.get("items")),
            "amount": None if hidden else mdec(row, "amount"),
        }
        for row in _rows(found, "buckets")
    ]
    return {
        "as_of": found.get("as_of"),
        "idle_days": found.get("idle_days"),
        "cost_month": found.get("cost_month"),
        "total_items": _count(total.get("items")),
        "idle_items": _count(idle.get("items")),
        "total_amount": total_amount,
        "idle_amount": idle_amount,
        "idle_pct": _pct(idle_amount, total_amount),
        "buckets": buckets,
        "top_idle": [_pick(row, _IDLE_FIELDS) for row in _rows(found) if row.get("idle") is True][:TOP],
        "truncated": found.get("truncated") is True,
    }


def merge_inventory(parts: dict[str, dict]) -> dict:
    blocks = list(parts.values())
    total: Decimal | None = ZERO
    idle: Decimal | None = ZERO
    merged: dict[Any, dict] = {}
    for block in blocks:
        total = madd(total, mdec(block, "total_amount"))
        idle = madd(idle, mdec(block, "idle_amount"))
        for row in block.get("buckets") or []:
            slot = merged.setdefault(
                (row["from_days"], row["to_days"]),
                {"from_days": row["from_days"], "to_days": row["to_days"], "items": 0, "amount": ZERO},
            )
            slot["items"] += _count(row.get("items"))
            slot["amount"] = madd(slot["amount"], mdec(row, "amount"))
    top = [{"acc": acc, **row} for acc, block in parts.items() for row in block.get("top_idle") or []]
    # 金额相同（或都被遮蔽）时库龄大的在前，没有入库记录（age_days 为 null）的最前，同单账套的 sort=age。
    top.sort(key=lambda row: (*_amount_order(row), row.get("age_days") is not None, -dec(row.get("age_days"))))
    return {
        "total_items": sum(_count(block.get("total_items")) for block in blocks),
        "idle_items": sum(_count(block.get("idle_items")) for block in blocks),
        "total_amount": total,
        "idle_amount": idle,
        "idle_pct": _pct(idle, total),
        "buckets": sorted(merged.values(), key=lambda row: row["from_days"] or 0),
        "top_idle": top[:TOP],
        "truncated": any(block.get("truncated") is True for block in blocks),
    }


# ---------- 生产 ----------


def shape_output(found: dict) -> dict:
    months: dict[str, dict] = {}
    for row in _rows(found):
        month = row.get("date")
        if isinstance(month, str):
            slot = months.setdefault(month, {"month": month, "qty": ZERO, "docs": 0})
            slot["qty"] += dec(row.get("qty"))
            slot["docs"] += _count(row.get("docs"))
    return _output([months[month] for month in sorted(months)], found.get("truncated") is True)


def _output(rows: list[dict], truncated: bool) -> dict:
    return {
        "months": rows,
        "qty": sum((row["qty"] for row in rows), ZERO),
        "docs": sum(row["docs"] for row in rows),
        "truncated": truncated,
    }


def merge_output(parts: dict[str, dict]) -> dict:
    months: dict[str, dict] = {}
    for block in parts.values():
        for row in block.get("months") or []:
            slot = months.setdefault(row["month"], {"month": row["month"], "qty": ZERO, "docs": 0})
            slot["qty"] += dec(row.get("qty"))
            slot["docs"] += _count(row.get("docs"))
    truncated = any(block.get("truncated") is True for block in parts.values())
    return _output([months[month] for month in sorted(months)], truncated)


def _mo_block(lines: int, completed: int, qty: Decimal, qualified: Decimal, truncated: bool) -> dict:
    return {
        "mo_lines": lines,
        "completed_lines": completed,
        "qty": qty,
        "qualified_in": qualified,
        "completion_pct": ratio(qualified, qty),
        "truncated": truncated,
    }


def shape_mo(found: dict) -> dict:
    rows = _rows(found)
    done = sum(1 for row in rows if dec(row.get("qty")) > ZERO and dec(row.get("qualified_in")) >= dec(row.get("qty")))
    qty = sum((dec(row.get("qty")) for row in rows), ZERO)
    qualified = sum((dec(row.get("qualified_in")) for row in rows), ZERO)
    return _mo_block(len(rows), done, qty, qualified, found.get("truncated") is True)


def merge_mo(parts: dict[str, dict]) -> dict:
    blocks = list(parts.values())
    counts = _sum_counts(blocks, ("mo_lines", "completed_lines"))
    sums = _qtys(blocks, ("qty", "qualified_in"))
    truncated = any(block.get("truncated") is True for block in blocks)
    return _mo_block(counts["mo_lines"], counts["completed_lines"], sums["qty"], sums["qualified_in"], truncated)


# ---------- 质量 ----------


def _quality(counts: dict[str, int], qtys: dict[str, Decimal]) -> dict:
    judged = counts["pass_docs"] + counts["fail_docs"]
    return {**counts, **qtys, "pass_pct": ratio(Decimal(counts["pass_docs"]), Decimal(judged))}


def shape_quality(found: dict) -> dict:
    totals = _block(found, "totals")
    return _quality(_counts(totals, _QUALITY_COUNTS), _qtys([totals], _QUALITY_QTY))


def merge_quality(parts: dict[str, dict]) -> dict:
    blocks = list(parts.values())
    return _quality(_sum_counts(blocks, _QUALITY_COUNTS), _qtys(blocks, _QUALITY_QTY))


# ---------- 采购、销售交付 ----------


def _delivery(counts: dict[str, int], rates: tuple[tuple[str, str, str], ...]) -> dict:
    return {
        **counts,
        **{name: ratio(Decimal(counts[num]), Decimal(counts[den])) for name, num, den in rates},
    }


def _shape_delivery(found: dict, spec: tuple) -> dict:
    required, optional, rates = spec
    totals = _block(found, "totals")
    counts = _counts(totals, required + tuple(key for key in optional if key in totals))
    counts["overdue_total"] = _count(found.get("overdue_total"))
    return {"as_of": found.get("as_of"), **_delivery(counts, rates)}


def _merge_delivery(parts: dict[str, dict], spec: tuple) -> dict:
    required, optional, rates = spec
    blocks = list(parts.values())
    keys = required + tuple(key for key in optional if any(key in block for block in blocks)) + ("overdue_total",)
    return _delivery(_sum_counts(blocks, keys), rates)


def shape_purchase(found: dict) -> dict:
    return _shape_delivery(found, _PURCHASE)


def merge_purchase(parts: dict[str, dict]) -> dict:
    return _merge_delivery(parts, _PURCHASE)


def shape_sales(found: dict) -> dict:
    return _shape_delivery(found, _SALES)


def merge_sales(parts: dict[str, dict]) -> dict:
    return _merge_delivery(parts, _SALES)


# ---------- 在手订单 ----------


def shape_backlog(found: dict) -> dict:
    totals = _block(found, "totals")
    return {
        "as_of": found.get("as_of"),
        "lines": _count(totals.get("lines")),
        "customers": _count(totals.get("customers")),
        "open_amount": mdec(totals, "open_amount"),
        "top_customers": [_pick(row, _CUSTOMER_FIELDS) for row in _rows(found)[:TOP]],
        "truncated": found.get("truncated") is True,
    }


def merge_backlog(parts: dict[str, dict]) -> dict:
    amount: Decimal | None = ZERO
    for block in parts.values():
        amount = madd(amount, mdec(block, "open_amount"))
    top = [{"acc": acc, **row} for acc, block in parts.items() for row in block.get("top_customers") or []]
    top.sort(key=lambda row: (row.get("open_amount") is None, -dec(row.get("open_amount"))))
    return {
        "lines": sum(_count(block.get("lines")) for block in parts.values()),
        "open_amount": amount,
        "top_customers": top[:TOP],
        "truncated": any(block.get("truncated") is True for block in parts.values()),
    }


SHAPE: dict[tuple[str, str], Callable[[dict], dict]] = {
    ("inventory", MAIN): shape_inventory,
    ("production", "output"): shape_output,
    ("production", "mo"): shape_mo,
    ("quality", "incoming"): shape_quality,
    ("quality", "product"): shape_quality,
    ("purchase_delivery", MAIN): shape_purchase,
    ("sales_delivery", MAIN): shape_sales,
    ("backlog", MAIN): shape_backlog,
}
MERGE: dict[tuple[str, str], Callable[[dict[str, dict]], dict]] = {
    ("inventory", MAIN): merge_inventory,
    ("production", "output"): merge_output,
    ("production", "mo"): merge_mo,
    ("quality", "incoming"): merge_quality,
    ("quality", "product"): merge_quality,
    ("purchase_delivery", MAIN): merge_purchase,
    ("sales_delivery", MAIN): merge_sales,
    ("backlog", MAIN): merge_backlog,
}


def shape_section(name: str, bodies: dict[str, dict | None]) -> Any:
    """一个账套一段的输出：只有 main 时就是那一部分，否则是 {part: 内容}（读不到的部分为 null）；各部分都读不到时为 None。"""
    shaped = {part: None if body is None else SHAPE[(name, part)](body) for part, body in bodies.items()}
    if all(value is None for value in shaped.values()):
        return None
    return shaped[MAIN] if MAIN in shaped else shaped


def merge_section(name: str, per_account: dict[str, Any]) -> Any:
    """各账套同一段相加。有账套这一段读不到时整段为 None，多部分的段里某一部分有账套读不到时那一部分为 None。"""
    if any(value is None for value in per_account.values()):
        return None
    if PARTS[name] == (MAIN,):
        return MERGE[(name, MAIN)](per_account)
    out: dict[str, Any] = {}
    for part in PARTS[name]:
        blocks = {acc: value[part] for acc, value in per_account.items()}
        out[part] = None if any(block is None for block in blocks.values()) else MERGE[(name, part)](blocks)
    return out


def incomplete(name: str, merged: Any) -> bool:
    """合并结果缺内容：整段为 None，或多部分的段里有一部分为 None。"""
    if merged is None:
        return True
    return PARTS[name] != (MAIN,) and any(value is None for value in merged.values())
