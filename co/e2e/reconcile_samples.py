"""对账的缺省期间和样本：从测试账套里取一个最近已结账的月份、一个有收发的存货、一个银行 / 现金末级科目。只读。

样本是账套里的编码，只在内存里传给路由和 U8 报表，不写进报告（报告只写「已取样」）。--set 可以指定。
"""

from __future__ import annotations

from datetime import date
from typing import Callable

from co.client.u8co_errors import U8CoError
from co.e2e.reconcile_fetch import Link, common, route_path
from co.e2e.reconcile_model import Period

SAMPLE_NAMES = ("inv", "bank_code", "cash_code")


def latest_closed(doc: dict) -> int | None:
    """close_status 响应里总账已结账的最后一个期间。"""
    best = None
    for row in doc.get("periods") or []:
        closed = row.get("closed") if isinstance(row, dict) else None
        if isinstance(closed, dict) and closed.get("GL") is True and isinstance(row.get("period"), int):
            best = max(best or 0, row["period"])
    return best


def default_period(link: Link, today: str) -> tuple[Period, str]:
    """登录年度和上一年度里总账已结账的最后一个月；都没有时取今天的上一个月。返回 (期间, 来源说明)。"""
    year = int(today[:4])
    for fiscal in (year, year - 1):
        fields = common(link.call)
        fields["fiscal_year"] = fiscal
        try:
            doc = link.client.call(route_path("reports/close_status"), fields)
        except U8CoError:
            continue
        month = latest_closed(doc)
        if month:
            return Period(fiscal, month), "总账最近已结账的月份"
    day = date.fromisoformat(today)
    return Period(day.year, day.month).previous(), "没有已结账月份，取上一个月"


def parse_sets(items: list[str]) -> dict[str, str]:
    out: dict[str, str] = {}
    for item in items:
        name, sep, value = item.partition("=")
        name = name.strip()
        if not sep or name not in SAMPLE_NAMES or not value.strip():
            raise ValueError("--set 要写成 名称=值，名称只能是 " + "、".join(SAMPLE_NAMES))
        out[name] = value.strip()
    return out


def _first(items: list, pick: Callable[[dict], str]) -> str:
    for item in items:
        if isinstance(item, dict):
            value = pick(item)
            if value:
                return value
    return ""


def _inv(link: Link, period: Period) -> str:
    fields = common(link.call)
    fields.update({"fiscal_year": period.year, "period_from": period.month, "period_to": period.month, "limit": 200})
    page = link.client.call(route_path("reports/ia_journal"), fields)
    return _first(page.get("items") or [], lambda item: str(item.get("inv_code") or ""))


def _account(link: Link, period: Period, kind: str) -> str:
    # 先取本月有发生的末级科目，再取有余额的，最后取任一带该属性的末级科目；都没有说明账套没有这类科目。
    for activity in ("moved", "nonzero", "all"):
        fields = common(link.call)
        fields.update({"date": period.last, "kind": kind, "activity": activity})
        page = link.client.call(route_path("reports/funds_daily"), fields)
        code = _first(page.get("items") or [], lambda item: str(item.get("code") or "") if item.get("leaf") else "")
        if code:
            return code
    return ""


def resolve(link: Link, period: Period, needs: set[str], given: dict[str, str]) -> tuple[dict, dict]:
    """返回 (样本, 每个样本的取得方式)。取不到的样本不放进结果，由调用方把相关配对记为 error。"""
    samples = dict(given)
    how = {name: "指定" for name in given}
    finders = {
        "inv": lambda: _inv(link, period),
        "bank_code": lambda: _account(link, period, "bank"),
        "cash_code": lambda: _account(link, period, "cash"),
    }
    for name in sorted(needs - set(given)):
        try:
            value = finders[name]()
        except U8CoError as exc:
            how[name] = "取样失败：" + exc.code
            continue
        if value:
            samples[name] = value
            how[name] = "已取样"
        else:
            how[name] = "本期没有可用的样本"
    return samples, how
