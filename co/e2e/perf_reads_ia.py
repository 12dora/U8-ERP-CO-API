"""读路由性能测量：存货流水账、存货明细账、发出商品汇总表。只读。

先按记账期间从登录月份往回（含上一年度）找最近一个有记录的月份，然后测：流水账一个月（翻页读完）、
该月记录最多的存货的明细账一个月和全年（翻页读完）、发出商品汇总表一个月和全年（翻页读完）。
记录里不写存货编码，只标明按存货过滤。
"""

from __future__ import annotations

from collections import Counter
from typing import Any

from co.e2e.perf_reads_groups import PAGE, PerfCtx
from co.e2e.perf_reads_probe import params_text, walk

R_JOURNAL = "reports/ia_journal"
R_LEDGER = "reports/ia_ledger"
R_EN = "reports/ia_en_summary"
# 全年明细账按缺省页大小翻页，量出续页（含结存现算）的耗时。
LEDGER_PAGE = 200


def _fields(ctx: PerfCtx, extra: dict[str, Any]) -> dict[str, Any]:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return {**base, **extra}


def _span(year: int, first: int, last: int) -> dict[str, Any]:
    return {"fiscal_year": year, "period_from": first, "period_to": last}


def _paged(ctx: PerfCtx, route: str, query: dict[str, Any], limit: int = PAGE) -> list[dict]:
    """按 next 读完，返回全部行。"""
    full = {**query, "limit": limit}
    shown = {**full, **({"inv": True} if "inv" in full else {})}
    pages = walk(
        ctx.probe, route,
        lambda after: params_text(**shown, after=after),
        lambda after: ctx.client.call("/v1/" + route, _fields(ctx, {**full, **({"after": after} if after else {})})),
    )
    return [row for page in pages for row in page.get("items") or []]


def _has_rows(ctx: PerfCtx, query: dict[str, Any]) -> bool:
    body = {**query, "limit": 1}
    payload = ctx.probe.call(
        R_JOURNAL, params_text(**body), lambda: ctx.client.call("/v1/" + R_JOURNAL, _fields(ctx, body))
    )
    return bool((payload or {}).get("items"))


def _latest_month(ctx: PerfCtx) -> tuple[int, int]:
    """（年度，期间）；两年内都没有记录时取登录年月。"""
    month = int(ctx.today[5:7])
    for year, top in ((ctx.year, month), (ctx.year - 1, 12)):
        for period in range(top, 0, -1):
            if _has_rows(ctx, _span(year, period, period)):
                return year, period
    return ctx.year, month


def _busiest(rows: list[dict]) -> str | None:
    counts = Counter(row["inv_code"] for row in rows if row.get("inv_code"))
    return counts.most_common(1)[0][0] if counts else None


def run_ia(ctx: PerfCtx) -> None:
    year, period = _latest_month(ctx)
    month = _span(year, period, period)
    whole = _span(year, 1, 12)
    inv = _busiest(_paged(ctx, R_JOURNAL, month))
    if inv:
        _paged(ctx, R_LEDGER, {**month, "inv": inv}, LEDGER_PAGE)
        _paged(ctx, R_LEDGER, {**whole, "inv": inv}, LEDGER_PAGE)
    _paged(ctx, R_EN, month)
    _paged(ctx, R_EN, whole)
