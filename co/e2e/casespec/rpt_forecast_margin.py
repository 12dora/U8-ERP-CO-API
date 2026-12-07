"""库存展望（`report-stock-forecast`）和销售毛利分析（`report-sales-margin`）只读用例：形状和自洽关系，不对照 U8 界面。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_FM_OPS 并入 ops_run）。
库存展望：每行 available = on_hand + in_total − out_total，合计各项等于来源分项之和；带明细（timeline）时每行的 events 按日期
升序、balance 逐笔累加、最后一笔等于 available；不按仓库分行的合计与按仓库分行的合计相同；截止日期越晚预计收发越多（单调）。
销售毛利分析：收入 − 取到成本的收入 = 没取到成本的收入，complete 与 uncosted_lines 一致，gross = costed_amount − cogs；
换一种分组（空分组、按存货）合计不变。账套里没有现存量或没有销售发票记 N/A。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask

LIMIT = 20
_TOL = Decimal("0.01")
_FORECAST = "/v1/reports/stock_forecast"
_MARGIN = "/v1/reports/sales_margin"
_INS = ("in_po", "in_arrival", "in_mo")
_OUTS = ("out_so", "out_dispatch", "out_mo_alloc")


def _dec(value: object) -> Decimal:
    return Decimal(str(value if value is not None else 0))


def _rows(payload: dict, key: str = "items") -> list[dict]:
    rows = payload.get(key)
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise ValueError(f"{key} 不是对象列表")
    return rows


def _item_problem(row: dict) -> str:
    keys = {"inv_code", "wh_code", "on_hand", "in_total", "out_total", "available", *_INS, *_OUTS}
    if not keys <= set(row):
        return "行缺字段"
    if abs(sum((_dec(row[key]) for key in _INS), Decimal(0)) - _dec(row["in_total"])) > _TOL:
        return "in_total 不等于各来源之和"
    if abs(sum((_dec(row[key]) for key in _OUTS), Decimal(0)) - _dec(row["out_total"])) > _TOL:
        return "out_total 不等于各来源之和"
    if abs(_dec(row["on_hand"]) + _dec(row["in_total"]) - _dec(row["out_total"]) - _dec(row["available"])) > _TOL:
        return "available 不等于 on_hand + in_total − out_total"
    return ""


def _events_problem(row: dict) -> str:
    events = row.get("events")
    if not isinstance(events, list):
        return "timeline 的行没有 events"
    dates = [str(event.get("date")) for event in events]
    if dates != sorted(dates):
        return "events 不是按日期升序"
    balance = _dec(row["on_hand"])
    for event in events:
        balance += _dec(event.get("qty_in")) - _dec(event.get("qty_out"))
        if abs(balance - _dec(event.get("balance"))) > _TOL:
            return "events 的 balance 不是逐笔累加"
    if abs(balance - _dec(row["available"])) > _TOL:
        return "最后一笔的 balance 不等于 available"
    return ""


def _total_problem(payload: dict) -> str:
    totals = payload.get("totals")
    if not isinstance(totals, dict) or not {"rows", "on_hand", "in_total", "out_total", "available"} <= set(totals):
        return "缺 totals 或其字段"
    if abs(_dec(totals["on_hand"]) + _dec(totals["in_total"]) - _dec(totals["out_total"]) - _dec(totals["available"])) > _TOL:
        return "totals.available 不等于 on_hand + in_total − out_total"
    return ""


def stock_forecast(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    payload = _ask(env, _FORECAST, {"limit": LIMIT})
    rows = _rows(payload)
    problem = _total_problem(payload) or next((p for p in map(_item_problem, rows) if p), "")
    if problem:
        return "FAIL", problem
    if payload["totals"]["rows"] == 0:
        return "N/A", "本账套没有现存量和未结的预计收发"
    timeline = _ask(env, _FORECAST, {"limit": 5, "timeline": True})
    problem = next((p for p in map(_events_problem, _rows(timeline)) if p), "")
    if problem:
        return "FAIL", problem
    merged = _ask(env, _FORECAST, {"by_wh": False, "limit": 1})
    for key in ("on_hand", "in_total", "out_total"):
        if abs(_dec(merged["totals"][key]) - _dec(payload["totals"][key])) > _TOL:
            return "FAIL", f"不按仓库分行的合计 {key} 与按仓库分行的不同"
    early = _ask(env, _FORECAST, {"date_to": "2000-01-01", "limit": 1})
    late = _ask(env, _FORECAST, {"date_to": "2099-12-31", "limit": 1})
    for key in ("in_total", "out_total"):
        if _dec(early["totals"][key]) > _dec(late["totals"][key]) + _TOL:
            return "FAIL", f"截止日期越晚 {key} 反而越少"
    totals = payload["totals"]
    return "PASS", f"{totals['rows']} 行，现存 {totals['on_hand']}、预计入 {totals['in_total']}、预计出 {totals['out_total']}"


def _group_problem(row: dict) -> str:
    keys = {"lines", "amount", "amount_tax", "costed_amount", "cogs", "gross", "gross_pct", "uncosted_lines", "uncosted_amount", "complete"}
    if not keys <= set(row):
        return "行缺字段"
    if row["complete"] != (row["uncosted_lines"] == 0) or row["uncosted_lines"] > row["lines"]:
        return "complete、uncosted_lines 与 lines 不一致"
    if abs(_dec(row["amount"]) - _dec(row["costed_amount"]) - _dec(row["uncosted_amount"])) > _TOL:
        return "amount 不等于 costed_amount + uncosted_amount"
    if row["cogs"] is None:
        return "" if row["gross"] is None and row["gross_pct"] is None else "没有成本时 gross、gross_pct 应为 null"
    if abs(_dec(row["costed_amount"]) - _dec(row["cogs"]) - _dec(row["gross"])) > _TOL:
        return "gross 不等于 costed_amount − cogs"
    return ""


def sales_margin(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    window = {"date_from": f"{env.year}-01-01", "date_to": env.today}
    payload = _ask(env, _MARGIN, {**window, "limit": LIMIT})
    rows = _rows(payload)
    problem = next((p for p in map(_group_problem, rows) if p), "") or _group_problem(payload.get("totals") or {})
    if problem:
        return "FAIL", problem
    empty = _ask(env, _MARGIN, {"date_from": "2000-01-01", "date_to": "2000-01-02", "group_by": []})
    if empty.get("count") != 0 or empty.get("groups") != 0 or empty.get("items") != [] or empty["totals"]["lines"] != 0:
        return "FAIL", "没有符合的发票行时应返回 count、groups 为 0 且 items 为空"
    totals = payload["totals"]
    if totals["lines"] == 0:
        return "N/A", "登录年度内本账套没有已复核的销售发票"
    if payload.get("truncated") is False and sum(int(row["lines"]) for row in rows) != totals["lines"]:
        return "FAIL", "各行 lines 之和不等于 totals.lines"
    for group in ([], ["inventory"]):
        other = _ask(env, _MARGIN, {**window, "group_by": group, "limit": 1})
        for key in ("lines", "amount", "costed_amount", "uncosted_lines"):
            if abs(_dec(other["totals"][key]) - _dec(totals[key])) > _TOL:
                return "FAIL", f"按 {group or '合计'} 分组的 totals.{key} 与按客户分组的不同"
    return "PASS", f"{totals['lines']} 行发票、{payload.get('groups')} 个客户，{totals['uncosted_lines']} 行没取到成本"


RPT_FM_OPS = {
    "report_stock_forecast": stock_forecast,
    "report_sales_margin": sales_margin,
}

_TITLES = (
    ("report_stock_forecast", "报表：库存展望（可用量、明细逐笔累加、分组与截止日期的一致性）", ("rpt:stock", "rpt:trace")),
    ("report_sales_margin", "报表：销售毛利分析（收入与成本拆分自洽、换分组合计不变）", ("rpt:trace",)),
)


def rpt_forecast_margin_cases() -> list[CaseSpec]:
    rows = []
    for op, title, tags in _TITLES:
        step = Step("custom", sql_name=op, id_from="none")
        rows.append(
            CaseSpec(
                op.replace("_", "-"),
                title,
                (),
                (step,),
                True,
                tags=frozenset(("wave:2", *tags)),
                routes=("/v1/reports/" + op[len("report_") :],),
            )
        )
    return rows
