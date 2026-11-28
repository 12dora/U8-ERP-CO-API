"""读路由性能测量：发货单开票收款勾对和生产订单明细。只读。

勾对：全年（翻页读完），再取全年最后一行所在月测一个月、该月第一个客户测一个客户一个月。
订单明细：两种日期口径各测全年（翻页）和一个月。全年指登录日期往前 364 天；账套里没有数据时按登录日期所在月测。
"""

from __future__ import annotations

import calendar
from datetime import date, timedelta
from typing import Any

from co.e2e.perf_reads_groups import PAGE, PerfCtx
from co.e2e.perf_reads_probe import params_text, walk

R_MATCH = "reports/dispatch_match"
R_LINES = "reports/mo_lines"
DATE_FIELDS = (("create", "create_date"), ("start", "start_date"))


def _fields(ctx: PerfCtx, extra: dict[str, Any]) -> dict[str, Any]:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return {**base, **extra}


def _year(today: str) -> dict[str, Any]:
    start = date.fromisoformat(today) - timedelta(days=364)
    return {"date_from": start.isoformat(), "date_to": today}


def _month(day: str) -> dict[str, Any]:
    first = date.fromisoformat(day).replace(day=1)
    last = first.replace(day=calendar.monthrange(first.year, first.month)[1])
    return {"date_from": first.isoformat(), "date_to": last.isoformat()}


def _paged(ctx: PerfCtx, route: str, query: dict[str, Any]) -> list[dict]:
    """按 next 读完，返回全部行。"""
    full = {**query, "limit": PAGE}
    # 记录里不写客户编码，只标明按客户过滤。
    shown = {**full, **({"partner": True} if "partner" in full else {})}
    pages = walk(
        ctx.probe, route,
        lambda after: params_text(**shown, after=after),
        lambda after: ctx.client.call("/v1/" + route, _fields(ctx, {**full, **({"after": after} if after else {})})),
    )
    return [row for page in pages for row in page.get("items") or []]


def _last_day(rows: list[dict], key: str, fallback: str) -> str:
    return max((str(row[key]) for row in rows if row.get(key)), default=fallback)


def run_dispatch(ctx: PerfCtx) -> None:
    rows = _paged(ctx, R_MATCH, _year(ctx.today))
    month = _month(_last_day(rows, "date", ctx.today))
    found = _paged(ctx, R_MATCH, month)
    partner = next((row["partner"] for row in found if row.get("partner")), None)
    if partner:
        _paged(ctx, R_MATCH, {**month, "partner": partner})


def run_molines(ctx: PerfCtx) -> None:
    for field, key in DATE_FIELDS:
        rows = _paged(ctx, R_LINES, {**_year(ctx.today), "date_field": field})
        _paged(ctx, R_LINES, {**_month(_last_day(rows, key, ctx.today)), "date_field": field})
