"""通用报表 /v1/reports/uap/catalog、describe、run：用 U8 自己的报表组件取数。混入 U8CoClient。

低频接口：常用报表请用专用的 report_* 方法。run 的列名就是 U8 结果表的列名，rows 按 columns 的顺序排列。
同一调用方、账套上一次只能运行一张报表，并有每分钟次数上限（429 rate_limited）；report_uap_run_all 翻页时
按建议的秒数等待后继续。过滤项是否存在、是否必填由桥判断，这里只校验请求的形状。
"""

from __future__ import annotations

import math
import re
import time
from collections.abc import Callable, Mapping
from dataclasses import dataclass, replace
from typing import TYPE_CHECKING, Any

from co.client.u8co_errors import U8CoError
from co.client.u8co_gl_arc import _common, _limit, _put_optional, _text

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

UAP_CATALOG = "/v1/reports/uap/catalog"
UAP_DESCRIBE = "/v1/reports/uap/describe"
UAP_RUN = "/v1/reports/uap/run"
# 桥运行报表的时间预算缺省 60 秒，另有登录和排队，读取超时不低于这个值。
UAP_RUN_TIMEOUT = 150.0
MAX_FILTERS = 100
MAX_CHOICES = 200
_MAX_TEXT = 1000
_SUB = re.compile(r"^[0-9A-Za-z_]{1,50}\Z")
# 429 的缺省等待秒数、单次最长等待秒数、同一页最多重试次数。
_WAIT_DEFAULT = 10
_WAIT_MAX = 120
_RETRIES = 12


@dataclass(frozen=True)
class UapCatalogQuery:
    sub: str = ""
    q: str = ""
    after: str = ""
    limit: int | None = None


@dataclass(frozen=True)
class UapRunQuery:
    """report 是报表标识或菜单编码。filters 的值是字符串、数字、布尔、字符串列表（多选）或 [起, 止]。"""

    report: str
    view: str = ""
    filters: Mapping[str, Any] | None = None
    after: str = ""
    limit: int | None = None


def uap_timeout(route: str, timeout: float) -> float:
    return max(timeout, UAP_RUN_TIMEOUT) if route == UAP_RUN else timeout


def _scalar_ok(value: object) -> bool:
    if type(value) is str:
        return len(value) <= _MAX_TEXT
    if type(value) in (int, bool):
        return True
    return type(value) is float and math.isfinite(value)


def _choices_ok(values: list) -> bool:
    return 1 <= len(values) <= MAX_CHOICES and all(type(one) is str and _scalar_ok(one) for one in values)


def _range_ok(values: list) -> bool:
    return len(values) == 2 and all(type(one) is not bool and _scalar_ok(one) for one in values)


def _value(name: str, value: object) -> object:
    if isinstance(value, (list, tuple)):
        items = list(value)
        if _choices_ok(items) or _range_ok(items):
            return items
    elif _scalar_ok(value):
        return value
    raise ValueError(f"过滤项 {name} 的值无效：可以是字符串、数字、布尔、字符串列表或 [起, 止]")


def _filters(filters: Mapping[str, Any] | None) -> dict[str, Any] | None:
    if filters is None:
        return None
    if not isinstance(filters, Mapping) or len(filters) > MAX_FILTERS:
        raise ValueError(f"filters 必须是对象，最多 {MAX_FILTERS} 项")
    return {_text(name, "过滤项名称", 100): _value(name, value) for name, value in filters.items()}


def _paging(fields: dict[str, Any], after: str, limit: int | None, top: int) -> None:
    _put_optional(fields, "after", after and _text(after, "after", 512))
    _put_optional(fields, "limit", _limit(limit, top))


def _report_fields(call: U8Call, report: str, view: str) -> dict[str, Any]:
    fields = _common(call)
    fields["report"] = _text(report, "report", 100)
    _put_optional(fields, "view", view and _text(view, "view", 100))
    return fields


def _wait_of(error: U8CoError) -> int:
    seconds = (error.detail or {}).get("retry_after_seconds")
    if type(seconds) is int and 1 <= seconds <= _WAIT_MAX:
        return seconds
    return _WAIT_DEFAULT


def _names(page: dict[str, Any]) -> list[Any]:
    return [column.get("name") for column in page.get("columns") or []]


class U8CoUapReportMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def report_uap_catalog(self, call: U8Call, query: UapCatalogQuery | None = None) -> dict[str, Any]:
        query = query or UapCatalogQuery()
        if query.sub and _SUB.fullmatch(query.sub) is None:
            raise ValueError("sub 只能是字母、数字或下划线")
        fields = _common(call)
        _put_optional(fields, "sub", query.sub)
        _put_optional(fields, "q", query.q and _text(query.q, "q", 60))
        _paging(fields, query.after, query.limit, 500)
        return self.call(UAP_CATALOG, fields)

    def report_uap_describe(self, call: U8Call, report: str, view: str = "") -> dict[str, Any]:
        return self.call(UAP_DESCRIBE, _report_fields(call, report, view))

    def report_uap_run(self, call: U8Call, query: UapRunQuery) -> dict[str, Any]:
        fields = _report_fields(call, query.report, query.view)
        _put_optional(fields, "filters", _filters(query.filters))
        _paging(fields, query.after, query.limit, 1000)
        return self.call(UAP_RUN, fields)

    def report_uap_run_all(
        self, call: U8Call, query: UapRunQuery, sleep: Callable[[float], None] = time.sleep
    ) -> dict[str, Any]:
        """从 query.after 起按 next 读到最后一页，合并 rows；其余字段取第一页，next 为 None。
        没给 limit 时每页 1000 行。任何一页失败都整体抛错，不返回不完整的结果。"""
        if query.limit is None:
            query = replace(query, limit=1000)
        first = self._uap_page(call, query, sleep)
        rows = list(first.get("rows") or [])
        after = first.get("next")
        seen = {query.after}
        while after:
            seen.add(after)
            page = self._uap_page(call, replace(query, after=after), sleep)
            if _names(page) != _names(first) or page.get("next") in seen:
                raise U8CoError(200, "bad_response", "翻页结果与第一页不一致，请从第一页重新查询")
            rows.extend(page.get("rows") or [])
            after = page.get("next")
        return {**first, "rows": rows, "next": None}

    def _uap_page(self, call: U8Call, query: UapRunQuery, sleep: Callable[[float], None]) -> dict[str, Any]:
        for _attempt in range(_RETRIES):
            try:
                return self.report_uap_run(call, query)
            except U8CoError as exc:
                if exc.status != 429:
                    raise
                sleep(_wait_of(exc))
        return self.report_uap_run(call, query)
