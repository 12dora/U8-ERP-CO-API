"""读路由性能测量：待制单清单和系统选项。只读。

应收、应付各取登录年度里最近一个有待制单行的月份，测缺省页、整月翻页和首行往来单位的整月查询；应收另测登录年度
全年翻页。系统选项测总账一次全部。
"""

from __future__ import annotations

import calendar
from typing import Any

from co.e2e.perf_reads_groups import PerfCtx
from co.e2e.perf_reads_probe import params_text, walk

R_PENDING = "reports/arap_pending_vouchers"
R_OPTIONS = "reports/options"
# 翻页页大小：接口上限。
PAGE = 200


def _send(ctx: PerfCtx, route: str, extra: dict[str, Any]) -> dict:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return ctx.client.call("/v1/" + route, {**base, **extra})


def _one(ctx: PerfCtx, route: str, body: dict[str, Any]) -> dict:
    return ctx.probe.call(route, params_text(**body), lambda: _send(ctx, route, body)) or {}


def _paged(ctx: PerfCtx, body: dict[str, Any]) -> list[dict]:
    query = {**body, "limit": PAGE}
    # 游标里带单号，记录里只写有没有。
    return walk(
        ctx.probe, R_PENDING,
        lambda after: params_text(**query, after=bool(after)),
        lambda after: _send(ctx, R_PENDING, {**query, **({"after": after} if after else {})}),
    )


def _by_partner(ctx: PerfCtx, body: dict[str, Any], rows: list[dict]) -> None:
    partner = next((row["partner"] for row in rows if row.get("partner")), "")
    if not partner:
        return
    query = {**body, "partner": partner}
    # 往来单位编码不写进记录。
    ctx.probe.call(R_PENDING, params_text(**body, partner=True), lambda: _send(ctx, R_PENDING, query))


def _month_range(year: int, month: int) -> dict[str, str]:
    last = calendar.monthrange(year, month)[1]
    return {"date_from": f"{year}-{month:02d}-01", "date_to": f"{year}-{month:02d}-{last:02d}"}


def _latest_month(ctx: PerfCtx, flag: str) -> dict[str, str]:
    """登录年度里从登录月份往前第一个有行的月份；都没有时取登录月份。"""
    current = int(ctx.today[5:7])
    for month in range(current, 0, -1):
        body = {"flag": flag, **_month_range(ctx.year, month), "limit": 1}
        if _one(ctx, R_PENDING, body).get("items"):
            return _month_range(ctx.year, month)
    return _month_range(ctx.year, current)


def _side(ctx: PerfCtx, flag: str) -> str:
    month = _latest_month(ctx, flag)
    body = {"flag": flag, **month}
    first = _one(ctx, R_PENDING, body)
    _paged(ctx, body)
    _by_partner(ctx, body, first.get("items") or [])
    return month["date_from"][:7]


def run_pending(ctx: PerfCtx) -> None:
    months = {flag: _side(ctx, flag) for flag in ("AR", "AP")}
    _paged(ctx, {"flag": "AR", "date_from": f"{ctx.year}-01-01", "date_to": ctx.today})
    _one(ctx, R_OPTIONS, {"sys_id": "GL"})
    ctx.notes["pending"] = {"months": months}
