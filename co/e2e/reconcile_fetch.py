"""对账取数：按 next 翻完我们的路由和桥的通用报表（reports/uap/run），有行数上限。只读。

UAP 运行只在第一页带 verify_readonly（桥在 GetSql 前后记 @@DBTS、索引更新计数和新建表数，返回 readonly_check；
带它时桥不用缓存）。后续页只带 after，过滤条件与第一页相同。429 按桥给的秒数等待后重试同一页。
"""

from __future__ import annotations

import time
from dataclasses import dataclass, field, replace
from typing import Any, Callable

from co.client.u8co_client import U8Call
from co.client.u8co_errors import U8CoError

ROW_CAP = 50000
PAGE_CAP = 500
UAP_LIMIT = 1000
UAP_RUN = "/v1/reports/uap/run"
_WAIT_DEFAULT = 10
_WAIT_MAX = 120
_RETRIES = 12


class TooBig(Exception):
    """超过行数上限：结果太大，不比较。"""


@dataclass(frozen=True)
class Link:
    """一次对账用的桥客户端、业务调用（账套、年度、操作员、登录日期）、行数上限，以及可替换的等待和计时。"""

    client: Any
    call: U8Call
    cap: int = ROW_CAP
    sleep: Callable[[float], None] = time.sleep
    clock: Callable[[], float] = time.perf_counter

    def with_call(self, call: U8Call) -> Link:
        return replace(self, call=call)


@dataclass
class Fetched:
    first: dict = field(default_factory=dict)
    items: list = field(default_factory=list)
    pages: int = 0
    ms: float = 0.0
    columns: list = field(default_factory=list)
    readonly_check: Any = None
    timing: dict = field(default_factory=dict)
    cache_hit: Any = None


def common(call: U8Call) -> dict[str, Any]:
    # 与其他路由相同的公共字段；password 由客户端换成 password_enc。
    return {"acc": call.acc, "year": call.year, "operator": call.operator, "password": call.password, "date": call.date}


def route_path(route: str) -> str:
    return "/v1/" + route.strip("/")


def _wait_of(error: U8CoError) -> int:
    seconds = (error.detail or {}).get("retry_after_seconds")
    if type(seconds) is int and 1 <= seconds <= _WAIT_MAX:
        return seconds
    return _WAIT_DEFAULT


def call_retry(link: Link, path: str, fields: dict) -> dict:
    """429 rate_limited 时等待后重试；其余错误原样抛出。"""
    for _attempt in range(_RETRIES):
        try:
            return link.client.call(path, dict(fields))
        except U8CoError as exc:
            if exc.status != 429:
                raise
            link.sleep(_wait_of(exc))
    return link.client.call(path, dict(fields))


def _advance(seen: set, nxt: object) -> bool:
    if nxt is None or nxt == "":
        return False
    if nxt in seen:
        raise U8CoError(200, "bad_response", "翻页游标没有前进")
    seen.add(nxt)
    return True


def walk_route(link: Link, route: str, params: dict, items_key: str = "items") -> Fetched:
    """我们的路由：从第一页按 next 读到最后；行数超过 link.cap 抛 TooBig。"""
    out = Fetched()
    start = link.clock()
    after: object = None
    seen: set = set()
    for _ in range(PAGE_CAP):
        fields = common(link.call)
        fields.update(params)
        if after is not None:
            fields["after"] = after
        page = link.client.call(route_path(route), fields)
        out.pages += 1
        if out.pages == 1:
            out.first = page
        out.items.extend(page.get(items_key) or [])
        if len(out.items) > link.cap or page.get("truncated") is True:
            raise TooBig(f"超过 {link.cap} 行或结果被截断，请缩小期间")
        after = page.get("next")
        if not _advance(seen, after):
            break
    else:
        raise TooBig(f"超过 {PAGE_CAP} 页，请缩小期间")
    out.ms = round((link.clock() - start) * 1000.0, 1)
    return out


def _uap_fields(call: U8Call, report: str, view: str, filters: dict) -> dict:
    fields = common(call)
    fields["report"] = report
    if view:
        fields["view"] = view
    fields["filters"] = filters
    fields["limit"] = UAP_LIMIT
    return fields


def _add_timing(total: dict, part: object) -> None:
    if not isinstance(part, dict):
        return
    for key in ("login_wait_ms", "getsql_ms", "read_ms"):
        value = part.get(key)
        if isinstance(value, (int, float)) and not isinstance(value, bool):
            total[key] = round(total.get(key, 0) + value, 1)


def _names(columns: list) -> list:
    return [col.get("name") for col in columns if isinstance(col, dict)]


def _take_page(out: Fetched, page: dict) -> None:
    if out.pages and _names(page.get("columns") or []) != _names(out.columns):
        raise U8CoError(200, "bad_response", "翻页结果的列与第一页不一致")
    out.pages += 1
    out.items.extend(page.get("rows") or [])
    _add_timing(out.timing, page.get("timing"))


def walk_uap(link: Link, report: str, view: str, filters: dict) -> Fetched:
    """U8 报表组件：第一页带 verify_readonly，之后按 next 翻页；行数超过 link.cap 抛 TooBig。"""
    out = Fetched()
    start = link.clock()
    base = _uap_fields(link.call, report, view, filters)
    page = call_retry(link, UAP_RUN, dict(base, verify_readonly=True))
    out.first = page
    out.columns = list(page.get("columns") or [])
    out.readonly_check = page.get("readonly_check")
    out.cache_hit = page.get("cache_hit")
    _take_page(out, page)
    seen: set = set()
    after = page.get("next")
    while _advance(seen, after):
        if len(out.items) > link.cap or out.pages >= PAGE_CAP:
            raise TooBig(f"U8 报表超过 {link.cap} 行，请缩小期间")
        page = call_retry(link, UAP_RUN, dict(base, after=after))
        _take_page(out, page)
        after = page.get("next")
    if len(out.items) > link.cap:
        raise TooBig(f"U8 报表超过 {link.cap} 行，请缩小期间")
    out.ms = round((link.clock() - start) * 1000.0, 1)
    return out
