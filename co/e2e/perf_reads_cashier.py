"""读路由性能测量：银行日记账和资金日报。只读。

先按登录日期查资金日报（缺省范围测一次典型调用，全部银行科目测一次并取科目清单）；再取最近一个有分录的月份，
测全部银行科目一个月（按最上级银行科目查，翻页）、分录最多的末级科目一个月和全年（翻页）。都含未记账凭证
（账套当年可能还没有记账）。
"""

from __future__ import annotations

from typing import Any

from co.e2e.perf_reads_groups import PAGE, PerfCtx
from co.e2e.perf_reads_probe import params_text, walk

R_DIARY = "reports/bank_diary"
R_FUNDS = "reports/funds_daily"


def _send(ctx: PerfCtx, route: str, extra: dict[str, Any]) -> dict:
    call = ctx.call
    base = {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}
    return ctx.client.call("/v1/" + route, {**base, **extra})


def _funds(ctx: PerfCtx, **extra: Any) -> list[dict]:
    body = {"include_unposted": True, **extra}
    payload = ctx.probe.call(
        R_FUNDS, params_text(date=ctx.call.date, **body), lambda: _send(ctx, R_FUNDS, body)
    )
    return (payload or {}).get("items") or []


def _roots(rows: list[dict]) -> list[str]:
    """清单里不在别的科目之下的科目。"""
    codes = [str(row["code"]) for row in rows if row.get("code")]
    return [code for code in codes if not any(code != other and code.startswith(other) for other in codes)]


def _query(code: str, first: int, last: int, limit: int) -> dict[str, Any]:
    return {"code": code, "period_from": first, "period_to": last, "include_unposted": True, "limit": limit}


def _paged(ctx: PerfCtx, code: str, first: int, last: int) -> list[dict]:
    query = _query(code, first, last, PAGE)
    return walk(
        ctx.probe, R_DIARY,
        lambda after: params_text(**query, after=after),
        lambda after: _send(ctx, R_DIARY, {**query, **({"after": after} if after else {})}),
    )


def _has_lines(ctx: PerfCtx, code: str, period: int) -> bool:
    query = _query(code, period, period, 1)
    payload = ctx.probe.call(R_DIARY, params_text(**query), lambda: _send(ctx, R_DIARY, query))
    return bool((payload or {}).get("line_count"))


def _latest_month(ctx: PerfCtx, roots: list[str]) -> int:
    month = int(ctx.today[5:7])
    for period in range(month, 0, -1):
        if any(_has_lines(ctx, code, period) for code in roots):
            return period
    return month


def _busiest(pages: list[dict], fallback: str) -> str:
    accounts = [one for page in pages for one in page.get("accounts") or []]
    if not accounts:
        return fallback
    return str(max(accounts, key=lambda one: one.get("line_count") or 0)["code"])


def run_cashier(ctx: PerfCtx) -> None:
    _funds(ctx)
    roots = _roots(_funds(ctx, kind="bank", activity="all"))
    if not roots:
        return
    month = _latest_month(ctx, roots)
    pages = [page for code in roots for page in _paged(ctx, code, month, month)]
    account = _busiest(pages, roots[0])
    _paged(ctx, account, month, month)
    _paged(ctx, account, 1, 12)
    ctx.notes["cashier"] = {"month": month, "top_accounts": len(roots)}
