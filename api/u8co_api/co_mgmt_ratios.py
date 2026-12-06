"""经营管理财务比率 /v1/co/mgmt/ratios：一次请求里按同一期间算资产负债表（co_mgmt_bs）和利润表（co_mgmt_pnl），
再从各自的按账套结果和合并结果里算偿债、杠杆、盈利、营运比率。整份结果按本路由自己的缓存键缓存（内层不单独缓存）。

盈利、周转按 365 ÷ days 年化（days 为 period_from 到 period_to 的自然日数），平均数取期初与期末的平均。
取不到、被遮蔽或分母 ≤ 0 的比率为 null，原因码在 missing。两部分都失败才抛错（同 mgmt/overview）。
"""

from __future__ import annotations

import calendar
import datetime as dt
from collections.abc import Callable
from decimal import Decimal
from typing import Any

from u8co_api.co_mgmt_bs import MASKED_REASON, Val, compute_bs, diff, quotient, solvency
from u8co_api.co_mgmt_core import MASKED, MgmtRun, dec, money, serve
from u8co_api.co_mgmt_lines import COGS, REVENUE
from u8co_api.co_mgmt_pnl import compute_pnl
from u8co_api.co_models_mgmt import MgmtPnlIn
from u8co_api.co_models_mgmt_fin import MgmtBsIn, MgmtRatiosIn
from u8co_api.errors import ApiError

PART_NAME = {"bs": "资产负债表", "pnl": "利润表"}
UNAVAILABLE = {"bs": "bs_unavailable", "pnl": "pnl_unavailable"}
NOT_FOUND = "not_found"
GROUPS = {
    "liquidity": ("current_ratio", "quick_ratio", "cash_ratio"),
    "leverage": ("debt_to_asset", "debt_to_equity", "equity_ratio"),
    "profitability": ("gross_margin_pct", "net_margin_pct", "roa_pct", "roe_pct"),
    "efficiency": ("inventory_days", "receivable_days", "payable_days", "cash_cycle_days", "asset_turnover"),
}
NOTE_FORMULAS = (
    "比率口径：平均数 =（期初 + 期末）÷ 2；年化系数 = 365 ÷ days；roa、roe = 净利润 × 年化系数 ÷ 平均总资产（平均所有者权益）；"
    "存货、应收、应付天数 = 平均余额 ÷ 营业成本（营业收入、营业成本）× days；现金周期 = 存货天数 + 应收天数 − 应付天数；"
    "总资产周转率 = 营业收入 × 年化系数 ÷ 平均总资产；速动比率扣除存货"
)
_YEAR = Decimal(365)
_HUNDRED = Decimal(100)
_TWO = Decimal(2)
_X1 = Decimal("0.1")
_X2 = Decimal("0.01")
_AVERAGED = {
    "avg_total_assets": ("total_assets",),
    "avg_total_equity": ("total_equity",),
    "avg_inventory": ("inventory",),
    "avg_receivables": ("notes_receivable", "accounts_receivable"),
    "avg_payables": ("notes_payable", "accounts_payable"),
}
_CLOSING = ("cash", "inventory", "current_assets", "current_liabilities", "total_assets", "total_liabilities", "total_equity")


def run_ratios(request, caller, action: str, _bridge_path: str, body: MgmtRatiosIn) -> dict[str, Any]:
    return serve(request, caller, action, body, lambda run: compute_ratios(run, body))


def period_days(fiscal_year: int, period_from: int, period_to: int) -> int:
    """period_from 月初到 period_to 月末的自然日数（含两端）。"""
    start = dt.date(fiscal_year, period_from, 1)
    end = dt.date(fiscal_year, period_to, calendar.monthrange(fiscal_year, period_to)[1])
    return (end - start).days + 1


def part_bodies(body: MgmtRatiosIn) -> dict[str, Any]:
    common = {
        "logins": list(body.logins),
        "fiscal_year": body.fiscal_year,
        "period_from": body.period_from,
        "period_to": body.period_to,
        "consolidate": body.consolidate,
        "include_unposted": body.include_unposted,
    }
    return {"bs": MgmtBsIn(**common), "pnl": MgmtPnlIn(**common)}


def _parts(run: MgmtRun, body: MgmtRatiosIn) -> tuple[dict[str, dict], list[str]]:
    bodies = part_bodies(body)
    computes: dict[str, Callable[[], dict]] = {
        "bs": lambda: compute_bs(run, bodies["bs"]),
        "pnl": lambda: compute_pnl(run, bodies["pnl"]),
    }
    parts: dict[str, dict] = {}
    warnings: list[str] = []
    failed: list[ApiError] = []
    for name, compute in computes.items():
        try:
            parts[name] = compute()
        except ApiError as exc:
            failed.append(exc)
            warnings.append(f"{PART_NAME[name]}全部账套读取失败（{exc.code}）：{exc.message}")
            continue
        warnings += [f"{PART_NAME[name]}：{line}" for line in parts[name].get("warnings") or []]
    if not parts:
        raise next((exc for exc in failed if exc.status != 403), failed[0])
    return parts, warnings


def compute_ratios(run: MgmtRun, body: MgmtRatiosIn) -> dict[str, Any]:
    parts, warnings = _parts(run, body)
    days = period_days(body.fiscal_year, body.period_from, body.period_to)
    by_account: dict[str, dict] = {}
    for acc in run.accs:
        if acc not in run.ok_accs:
            continue
        views = {name: _ok(parts.get(name), acc) for name in PART_NAME}
        if all(view is None for view in views.values()):
            by_account[acc] = _failure(parts, acc)
            continue
        by_account[acc] = {"ok": True, **ratios_view(views["bs"], views["pnl"], days)}
    complete = (
        len(run.ok_accs) == len(run.accs)
        and len(parts) == len(PART_NAME)
        and all(part.get("complete") is True for part in parts.values())
    )
    out: dict[str, Any] = {
        "by_account": by_account,
        "warnings": warnings,
        "complete": complete,
        "eliminations": [dict(item, report=name) for name, part in parts.items() for item in part.get("eliminations") or []],
        "notes": list(dict.fromkeys([NOTE_FORMULAS, *(note for part in parts.values() for note in part.get("notes") or [])])),
    }
    if run.consolidating and complete:
        found = {name: part.get("consolidated") for name, part in parts.items()}
        ready = all(isinstance(view, dict) for view in found.values())
        out["consolidated"] = ratios_view(found["bs"], found["pnl"], days) if ready else None
    return out


def _ok(part: dict | None, acc: str) -> dict | None:
    found = ((part or {}).get("by_account") or {}).get(acc)
    return found if isinstance(found, dict) and found.get("ok") is True else None


def _failure(parts: dict[str, dict], acc: str) -> dict[str, Any]:
    """两部分都读不到的账套：取先读到的那份失败结果。"""
    for part in parts.values():
        found = (part.get("by_account") or {}).get(acc)
        if isinstance(found, dict):
            return found
    return {"ok": False, "status": 503, "error": {"code": "unavailable", "message": "资产负债表和利润表都读不到"}}


def _number(raw: object) -> Decimal | None:
    return None if raw is None else dec(raw)


def bs_reader(view: dict | None) -> Callable[[str, str], Val]:
    """value(id, column)：资产负债表行或合计行的期初（opening）、期末（closing）数。"""
    if view is None:
        return lambda _key, _column: (None, UNAVAILABLE["bs"])
    cells = {row.get("id"): row for row in view.get("lines") or [] if isinstance(row, dict)}
    cells.update(view.get("totals") or {})

    def value(key: str, column: str) -> Val:
        cell = cells.get(key)
        if not isinstance(cell, dict):
            return None, NOT_FOUND
        number = _number(cell.get(column))
        return (number, None) if number is not None else (None, MASKED_REASON)

    return value


def pnl_reader(view: dict | None) -> Callable[[str], Val]:
    """value(id)：利润表行或派生行的期间合计。"""
    if view is None:
        return lambda _key: (None, UNAVAILABLE["pnl"])
    totals = {row.get("id"): row.get("total") for row in view.get("lines") or [] if isinstance(row, dict)}

    def value(key: str) -> Val:
        if key not in totals:
            return None, NOT_FOUND
        number = _number(totals[key])
        return (number, None) if number is not None else (None, MASKED_REASON)

    return value


def average(value: Callable[[str, str], Val], keys: tuple[str, ...]) -> Val:
    """各行期初、期末之和的平均。"""
    total = Decimal(0)
    for key in keys:
        for column in ("opening", "closing"):
            number, reason = value(key, column)
            if number is None:
                return None, reason
            total += number
    return total / _TWO, None


def _inputs(bs: Callable[[str, str], Val], pnl: Callable[[str], Val]) -> dict[str, Val]:
    found: dict[str, Val] = {"revenue": pnl(REVENUE), "cogs": pnl(COGS), "net_profit": pnl("net_profit")}
    found["gross_profit"] = diff(found["revenue"], found["cogs"])
    found.update({name: average(bs, keys) for name, keys in _AVERAGED.items()})
    found.update({key: bs(key, "closing") for key in _CLOSING})
    return found


def _scaled(value: Val, factor: Decimal) -> Val:
    return (value[0] * factor, None) if value[0] is not None else value


def _cycle(parts: list[tuple[float | None, str | None]]) -> tuple[float | None, str | None]:
    for number, reason in parts:
        if number is None:
            return None, reason
    inventory, receivable, payable = (Decimal(str(number)) for number, _reason in parts)
    return float((inventory + receivable - payable).quantize(_X1)), None


def compute_block(inputs: dict[str, Val], days: int) -> dict[str, tuple[float | None, str | None]]:
    """全部比率：id →（值, 原因码）。"""
    year = _YEAR / Decimal(days)
    span = Decimal(days)
    revenue, cogs = inputs["revenue"], inputs["cogs"]
    found = solvency(lambda key: inputs[key])
    found.update(
        gross_margin_pct=quotient(inputs["gross_profit"], revenue, _X2, _HUNDRED),
        net_margin_pct=quotient(inputs["net_profit"], revenue, _X2, _HUNDRED),
        roa_pct=quotient(_scaled(inputs["net_profit"], year), inputs["avg_total_assets"], _X2, _HUNDRED),
        roe_pct=quotient(_scaled(inputs["net_profit"], year), inputs["avg_total_equity"], _X2, _HUNDRED),
        inventory_days=quotient(inputs["avg_inventory"], cogs, _X1, span),
        receivable_days=quotient(inputs["avg_receivables"], revenue, _X1, span),
        payable_days=quotient(inputs["avg_payables"], cogs, _X1, span),
        asset_turnover=quotient(_scaled(revenue, year), inputs["avg_total_assets"], _X2),
    )
    found["cash_cycle_days"] = _cycle([found["inventory_days"], found["receivable_days"], found["payable_days"]])
    return found


def ratios_view(bs_view: dict | None, pnl_view: dict | None, days: int) -> dict[str, Any]:
    inputs = _inputs(bs_reader(bs_view), pnl_reader(pnl_view))
    found = compute_block(inputs, days)
    out: dict[str, Any] = {
        "days": days,
        "ratios": {group: {key: found[key][0] for key in keys} for group, keys in GROUPS.items()},
        "inputs": {key: None if value[0] is None else money(value[0]) for key, value in inputs.items()},
        "missing": {key: reason for keys in GROUPS.values() for key in keys if (reason := found[key][1]) is not None},
    }
    masked = sorted({name for view in (bs_view, pnl_view) if view for name in view.get(MASKED) or []})
    if masked:
        out[MASKED] = masked
    return out
