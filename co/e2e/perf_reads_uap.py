"""读路由性能测量：通用报表 reports/uap/run（U8 自己的报表组件）。只读。

两张已验证的报表各测登录日期上一个月的整月：第一页（组件取数 + 复制 + 读一页）和下一页（只读桥的缓存表）。
发货单开票收款勾对表按 dDate，完工产品成本明细表按 iperiod（yyyyMM）。验收：第一页 ≤ 5 秒，下一页 ≤ 0.5 秒。
"""

from __future__ import annotations

from datetime import date, timedelta
from typing import Any

from co.e2e.perf_reads_groups import PerfCtx
from co.e2e.perf_reads_probe import params_text

R_RUN = "reports/uap/run"
LIMIT = 200


def _last_month(today: str) -> tuple[date, date]:
    end = date.fromisoformat(today[:10]).replace(day=1) - timedelta(days=1)
    return end.replace(day=1), end


def _reports(today: str) -> list[tuple[str, str, dict[str, Any]]]:
    first, last = _last_month(today)
    period = first.strftime("%Y%m")
    return [
        ("sa_dispatch_match", "SA[__]发货单开票收款勾对表", {"dDate": [first.isoformat(), last.isoformat()]}),
        ("ca_finished", "CA0512", {"iperiod": [period, period]}),
    ]


def _fields(ctx: PerfCtx, extra: dict[str, Any]) -> dict[str, Any]:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return {**base, **extra}


def run_uap(ctx: PerfCtx) -> None:
    for label, report, filters in _reports(ctx.today):
        body = {"report": report, "filters": filters, "limit": LIMIT}
        first = ctx.probe.call(
            R_RUN, params_text(report=label, page=1), lambda b=body: ctx.client.call("/v1/" + R_RUN, _fields(ctx, b))
        )
        nxt = (first or {}).get("next")
        if nxt:
            page2 = {**body, "after": nxt}
            ctx.probe.call(
                R_RUN, params_text(report=label, page=2), lambda b=page2: ctx.client.call("/v1/" + R_RUN, _fields(ctx, b))
            )
