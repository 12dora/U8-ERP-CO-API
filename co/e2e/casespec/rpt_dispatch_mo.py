"""发货单开票收款勾对（dispatch_match）、生产订单明细（mo_lines）、子件明细（mo_allocations）和用料检查（material_check）只读用例。
不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_DM_OPS 并入 ops_run）。区间取登录日期往前 365 天。
勾对：翻两页，行按（发货日期、id、line_id）递增且合计不变；取首行那一天读全，各行之和等于 totals；open_only 的行确有未开票数量或
未回款金额。订单明细：两种日期口径各翻两页、排序正确；status 过滤只出该状态；include_issued 才有 issued_qty；换日期口径用旧游标 400。
区间内没有数据记 N/A。超过 366 天的区间另用一步核对 400。
子件明细：翻两页按（需求日期、子件行）递增；only_short 只出缺料行。用料检查：取一个有子件行的产品，缺料不超过需求。
"""

from __future__ import annotations

import datetime as dt
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step, call
from co.e2e.casespec.readonly import _ask
from co.e2e.casespec.steps import auth_fields, invoke

LIMIT = 5
_MATCH = "/v1/reports/dispatch_match"
_LINES = "/v1/reports/mo_lines"
_ALLOCS = "/v1/reports/mo_allocations"
_CHECK = "/v1/reports/material_check"
# 合计键 → 每行允许的舍入误差。
_SUMS = (
    ("shipped_qty", Decimal("0.000001")),
    ("invoiced_qty", Decimal("0.000001")),
    ("shipped_nat_amount", Decimal("0.01")),
    ("invoiced_nat_amount", Decimal("0.01")),
    ("received_nat_amount", Decimal("0.01")),
)


def _window(env: Env) -> dict:
    today = env.today[:10]
    start = dt.date.fromisoformat(today) - dt.timedelta(days=365)
    return {"date_from": start.isoformat(), "date_to": today}


def _dec(value: object) -> Decimal:
    return Decimal(str(value if value is not None else 0))


def _rows(payload: dict) -> list[dict]:
    rows = payload.get("items")
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise ValueError("items 不是对象列表")
    return rows


def _pages(env: Env, route: str, body: dict, keys: tuple[str, ...]) -> tuple[list[dict], dict, str]:
    """读前两页，返回（两页的行、第一页响应、问题说明）。"""
    first = _ask(env, route, dict(body, limit=LIMIT))
    rows = _rows(first)
    if len(rows) > LIMIT or (first.get("next") and len(rows) != LIMIT):
        return rows, first, "行数超过 limit，或有下一页但本页不满"
    if first.get("next"):
        second = _ask(env, route, dict(body, limit=LIMIT, after=first["next"]))
        if second.get("totals") != first.get("totals"):
            return rows, first, "翻页后 totals 变了"
        if not _rows(second):
            return rows, first, "有 next 但下一页没有行"
        rows = rows + _rows(second)
    order = [tuple(row[key] for key in keys) for row in rows]
    if order != sorted(set(order)):
        return rows, first, "行没有按游标键递增，或翻页有重复"
    return rows, first, ""


def _sum_problem(payload: dict) -> str:
    rows, totals = _rows(payload), payload.get("totals") or {}
    if payload.get("next") is not None:
        return ""
    if totals.get("count") != len(rows):
        return "totals.count 不等于行数"
    for key, step in _SUMS:
        if abs(sum((_dec(row[key]) for row in rows), Decimal(0)) - _dec(totals.get(key))) > step * len(rows):
            return f"各行 {key} 之和不等于 totals.{key}"
    return ""


def dispatch_match(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    body = dict(_window(env), include_unverified=True)
    rows, first, problem = _pages(env, _MATCH, body, ("date", "id", "line_id"))
    if problem:
        return "FAIL", problem
    totals = first.get("totals")
    if not isinstance(totals, dict) or "count" not in totals:
        return "FAIL", "缺 totals"
    if not rows:
        return ("N/A", "本账套近一年没有发货单") if totals["count"] == 0 else ("FAIL", "有合计但没有行")
    day = dict(body, date_from=rows[0]["date"], date_to=rows[0]["date"], limit=1000)
    problem = _sum_problem(_ask(env, _MATCH, day))
    if problem:
        return "FAIL", problem
    pending = _rows(_ask(env, _MATCH, dict(body, open_only=True, limit=LIMIT)))
    if any(_dec(row["open_invoice_qty"]) == 0 and _dec(row["open_receipt"]) == 0 for row in pending):
        return "FAIL", "open_only 返回了已开票已回款的行"
    return "PASS", f"{totals['count']} 行，未结 {len(pending)} 行（首页）"


def _lines_problem(env: Env, body: dict) -> str:
    opened = _rows(_ask(env, _LINES, dict(body, status=["open"], include_issued=True, limit=LIMIT)))
    if any(row.get("status") != "open" or "issued_qty" not in row for row in opened):
        return "status 过滤或 include_issued 不对"
    first = _ask(env, _LINES, dict(body, limit=1))
    if any("issued_qty" in row for row in _rows(first)):
        return "没要 include_issued 却返回了 issued_qty"
    if first.get("next"):
        fields = auth_fields(env)
        fields.update(body, date_field="start", after=first["next"])
        status, payload = invoke(env.client, _LINES, fields)
        if status != 400:
            return f"换日期口径用旧游标应为 400，实际 {status} {payload.get('code')}"
    return ""


def mo_lines(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    body = _window(env)
    rows, _first, problem = _pages(env, _LINES, body, ("create_date", "mo_id", "line_id"))
    if problem:
        return "FAIL", problem
    started = dict(body, date_field="start")
    start_rows, _first, problem = _pages(env, _LINES, started, ("start_date", "mo_id", "line_id"))
    problem = problem or _lines_problem(env, body)
    if problem:
        return "FAIL", problem
    if not rows and not start_rows:
        return "N/A", "本账套近一年没有生产订单"
    return "PASS", f"按制单日期 {len(rows)} 行、按开工日期 {len(start_rows)} 行（前两页）"


def mo_allocations(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    body = dict(_window(env))
    rows, _first, problem = _pages(env, _ALLOCS, body, ("demand_date", "allocate_id"))
    if problem:
        return "FAIL", problem
    stocked = dict(body, include_stock=True, only_short=True, limit=LIMIT)
    short = _rows(_ask(env, _ALLOCS, stocked))
    if any(_dec(row["shortage"]) <= 0 or _dec(row["shortage"]) > _dec(row["remaining"]) for row in short):
        return "FAIL", "only_short 返回了不缺料或缺料超过未领的行"
    if not rows:
        return "N/A", "本账套近一年没有生产订单子件"
    return "PASS", f"{len(rows)} 行（前两页），缺料 {len(short)} 行（首页）"


def material_check(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    found = _rows(_ask(env, _ALLOCS, dict(_window(env), limit=1)))
    if not found:
        return "N/A", "本账套近一年没有生产订单子件"
    body = {"items": [{"inv": found[0]["inv_code"], "qty": 100}], "levels": 3}
    answer = _ask(env, _CHECK, body)
    rows = _rows(answer)
    if any(row["shortage"] is not None and not 0 <= _dec(row["shortage"]) <= _dec(row["required"]) for row in rows):
        return "FAIL", "缺料数量超出需求范围"
    if not rows and not answer.get("no_bom"):
        return "FAIL", "有物料清单的产品没有子件"
    return "PASS", f"子件 {len(rows)} 个，无清单产品 {len(answer.get('no_bom') or [])} 个"


RPT_DM_OPS = {
    "report_dispatch_match": dispatch_match,
    "report_mo_lines": mo_lines,
    "report_mo_allocations": mo_allocations,
    "report_material_check": material_check,
}

# （操作名、标题、路由）
_CASES = (
    ("report_dispatch_match", "报表：发货单开票收款勾对（翻页、合计等于各行之和、未结过滤）", _MATCH),
    ("report_mo_lines", "报表：生产订单明细（两种日期口径翻页、状态过滤、已领数量）", _LINES),
    ("report_mo_allocations", "报表：生产订单子件明细（翻页、缺料过滤）", _ALLOCS),
    ("report_material_check", "报表：用料检查（多层展开、缺料）", _CHECK),
)
# 超过 366 天要拒绝的路由。
_SPANNED = (_MATCH, _LINES)
# 超过 366 天的区间。
_WIDE = (("date_from", "2025-01-01"), ("date_to", "2026-01-02"))


def rpt_dispatch_mo_cases() -> list[CaseSpec]:
    rows = []
    for op, title, route in _CASES:
        steps = (Step("custom", sql_name=op, id_from="none"),)
        if route in _SPANNED:
            steps = (call(route, _WIDE, status=400, code="bad_request"), *steps)
        rows.append(
            CaseSpec(
                op.replace("_", "-"),
                title,
                (),
                steps,
                True,
                tags=frozenset(("wave:2", "rpt:trace")),
                routes=(route,),
            )
        )
    return rows
