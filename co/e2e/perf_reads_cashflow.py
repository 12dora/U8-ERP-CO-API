"""读路由性能测量：现金流量明细表和现金流量凭证查询。只读。

先查一次现金流量统计取最近一个有发生额的期间，然后测：明细表一个月（翻页）、明细表全年（翻页）、凭证查询一个月（翻页）。
都含未记账凭证（账套当年可能还没有记账）。
"""

from __future__ import annotations

from typing import Any

from co.e2e.perf_reads_groups import PAGE, PerfCtx
from co.e2e.perf_reads_probe import params_text, walk

R_FLOW = "reports/cash_flow"
R_DETAIL = "reports/cash_flow_detail"
R_VOUCHERS = "reports/cash_flow_vouchers"


def _fields(ctx: PerfCtx, extra: dict[str, Any]) -> dict[str, Any]:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return {**base, **extra}


def _latest_period(payload: dict | None, fallback: int) -> int:
    rows = (payload or {}).get("items") or []
    found = [int(key) for row in rows for key, value in (row.get("periods") or {}).items() if value]
    return max(found, default=fallback)


def _paged(ctx: PerfCtx, route: str, first: int, last: int) -> list[dict]:
    query = {"period_from": first, "period_to": last, "include_unposted": True, "limit": PAGE}
    return walk(
        ctx.probe, route,
        lambda after: params_text(**query, after=after),
        lambda after: ctx.client.call("/v1/" + route, _fields(ctx, {**query, **({"after": after} if after else {})})),
    )


def run_cashflow(ctx: PerfCtx) -> None:
    body = {"period_from": 1, "period_to": 12, "include_unposted": True}
    totals = ctx.probe.call(R_FLOW, params_text(**body), lambda: ctx.client.call("/v1/" + R_FLOW, _fields(ctx, body)))
    month = _latest_period(totals, int(ctx.today[5:7]))
    _paged(ctx, R_DETAIL, month, month)
    _paged(ctx, R_DETAIL, 1, 12)
    _paged(ctx, R_VOUCHERS, month, month)
