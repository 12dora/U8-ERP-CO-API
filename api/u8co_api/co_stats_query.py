"""调用统计的查询：按时间范围合并小时桶，算百分位和平均值；列出可考虑改做专用接口的通用报表。"""

from __future__ import annotations

import re
from collections.abc import Mapping
from datetime import datetime, timedelta

from u8co_api.co_stats_bucket import Bucket, percentile
from u8co_api.co_stats_capture import UAP_RUN
from u8co_api.co_stats_store import StatsStore
from u8co_api.errors import bad_request

# 不给 from 时查最近几天（含 to 当天）。
USAGE_DAYS = 7
_DAY = re.compile(r"20[0-9]{2}-[0-9]{2}-[0-9]{2}\Z")
_HOUR = re.compile(r"20[0-9]{2}-[0-9]{2}-[0-9]{2}T[0-9]{2}\Z")


def hour_of(moment: datetime) -> str:
    return moment.isoformat()[:13]


def hour_range(start: str | None, end: str | None, now: datetime) -> tuple[str, str]:
    """from、to（UTC，日期或到小时，首尾都含）换成小时键。缺省 to 为当前小时，from 为含 to 当天在内的最近 7 天。"""
    last = _parse(end, "to", 23) if end else hour_of(now)
    if start:
        first = _parse(start, "from", 0)
    else:
        day = datetime.strptime(last[:10], "%Y-%m-%d") - timedelta(days=USAGE_DAYS - 1)
        first = hour_of(day)
    if first > last:
        raise bad_request("from 不能晚于 to", field="from")
    return first, last


def _parse(text: str, field: str, hour: int) -> str:
    try:
        if _DAY.fullmatch(text):
            return hour_of(datetime.strptime(text, "%Y-%m-%d").replace(hour=hour))
        if _HOUR.fullmatch(text):
            return hour_of(datetime.strptime(text, "%Y-%m-%dT%H"))
    except ValueError:
        pass
    raise bad_request(f"{field} 必须是 yyyy-MM-dd 或 yyyy-MM-ddTHH（UTC）", field=field)


def summarize(bucket: Bucket) -> dict:
    count = bucket.count
    return {
        "count": count,
        "errors_4xx": bucket.err_4xx,
        "errors_5xx": bucket.err_5xx,
        "p50_ms": percentile(bucket, 50),
        "p95_ms": percentile(bucket, 95),
        "p99_ms": percentile(bucket, 99),
        "avg_ms": round(bucket.sum_ms / count, 1) if count else None,
        "max_ms": bucket.max_ms if count else None,
        "rows": bucket.rows_sum,
        "bytes": bucket.bytes_sum,
        "cache_hits": bucket.cache_hits,
        "bridge_timing": _timing(bucket),
    }


def _timing(bucket: Bucket) -> dict | None:
    timed = bucket.timed
    if not timed:
        return None
    return {
        "calls": timed,
        "avg_login_wait_ms": round(bucket.bridge_login_wait_ms_sum / timed, 1),
        "avg_getsql_ms": round(bucket.bridge_getsql_ms_sum / timed, 1),
        "avg_read_ms": round(bucket.bridge_read_ms_sum / timed, 1),
    }


def usage(store: StatsStore, hours: tuple[str, str], group: str, only: Mapping[str, str]) -> dict:
    found = store.aggregate(group, hours, only)
    total = Bucket()
    for _key, bucket in found:
        total.merge(bucket)
    return {
        "ok": True,
        "from": hours[0],
        "to": hours[1],
        "group_by": group,
        "items": [{"key": key or None, **summarize(bucket)} for key, bucket in found],
        "total": summarize(total),
    }


def candidates(store: StatsStore, now: datetime, rule: tuple[int, float, int]) -> dict:
    """rule 是 (天数, 日均调用门槛, p95 毫秒门槛)。通用报表接口里，日均调用或 p95 超过门槛（严格大于）的报表；
    日均按整个时间窗的天数平均。只列出，不做任何改动。"""
    days, min_daily, min_p95 = rule
    # 首尾两个小时都含：起点取 days×24-1 小时前，连当前小时正好 days×24 个小时桶。
    hours = (hour_of(now - timedelta(hours=days * 24 - 1)), hour_of(now))
    items = []
    for report, bucket in store.aggregate("report", hours, {"endpoint": UAP_RUN}):
        daily = bucket.count / days
        p95 = percentile(bucket, 95)
        slow = p95 is not None and p95 > min_p95
        reasons = [name for name, hit in (("daily_calls", daily > min_daily), ("p95", slow)) if hit]
        if reasons:
            items.append({"report": report, "daily_calls": round(daily, 2), "reasons": reasons, **summarize(bucket)})
    return {
        "ok": True,
        "from": hours[0],
        "to": hours[1],
        "days": days,
        "min_daily_calls": min_daily,
        "min_p95_ms": min_p95,
        "items": items,
    }
