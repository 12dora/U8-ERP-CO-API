"""读路由性能测量：完工产品成本明细和在产品成本明细。只读。

先从登录月份往回（含上一年度）找最近一个有完工成本明细的期间，然后测：完工一个期间第一页、一个期间翻页读完、
以该期间结尾的三个期间第一页、在产一个期间翻页读完。合计只在第一页计算，翻页读完的后续各页只取明细行。
"""

from __future__ import annotations

from typing import Any

from co.e2e.perf_reads_groups import PAGE, PerfCtx
from co.e2e.perf_reads_probe import params_text, walk

R_FINISHED = "reports/cost_finished"
R_WIP = "reports/cost_wip"


def _fields(ctx: PerfCtx, extra: dict[str, Any]) -> dict[str, Any]:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return {**base, **extra}


def _span(year: int, first: int, last: int) -> dict[str, Any]:
    return {"fiscal_year": year, "period_from": first, "period_to": last}


def _page(ctx: PerfCtx, route: str, query: dict[str, Any]) -> dict | None:
    return ctx.probe.call(route, params_text(**query), lambda: ctx.client.call("/v1/" + route, _fields(ctx, query)))


def _paged(ctx: PerfCtx, route: str, query: dict[str, Any]) -> None:
    full = {**query, "limit": PAGE}
    walk(
        ctx.probe, route,
        lambda after: params_text(**full, after=after),
        lambda after: ctx.client.call("/v1/" + route, _fields(ctx, {**full, **({"after": after} if after else {})})),
    )


def _latest_month(ctx: PerfCtx) -> tuple[int, int]:
    """（年度，期间）；两年内都没有成本数据时取登录年月。"""
    month = int(ctx.today[5:7])
    for year, top in ((ctx.year, month), (ctx.year - 1, 12)):
        for period in range(top, 0, -1):
            payload = _page(ctx, R_FINISHED, {**_span(year, period, period), "limit": 1})
            if (payload or {}).get("items"):
                return year, period
    return ctx.year, month


def run_ca(ctx: PerfCtx) -> None:
    year, period = _latest_month(ctx)
    month = _span(year, period, period)
    first = max(1, period - 2)
    _page(ctx, R_FINISHED, {**month, "limit": PAGE})
    _paged(ctx, R_FINISHED, month)
    _page(ctx, R_FINISHED, {**_span(year, first, first + 2), "limit": PAGE})
    _paged(ctx, R_WIP, month)
