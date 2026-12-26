"""GET /metrics：Prometheus 文本格式 0.0.4 的调用指标。

计数只在本进程内存里，重启归零；不依赖调用统计库（U8CO_STATS_DB）。唯一的喂数点在审计中间件（calllog）。
标签只有路由模板、调用方名称（信任项或密钥的 name）、ok 或错误码、桥名和版本号，不带账套、操作员、单据和报表。
/healthz 和 /metrics 的请求不计数。读取权限与 /v1/co/stats/usage 相同。
"""

from __future__ import annotations

import threading
from collections import Counter
from collections.abc import Iterable, Iterator

from fastapi import Depends, FastAPI, Request
from fastapi.responses import Response

from u8co_api.auth import Caller
from u8co_api.bridge_state import OK, PENDING
from u8co_api.bridge_watch import BridgeWatch
from u8co_api.co_access import may_read_stats
from u8co_api.co_bridge import _STATUS_BY_CODE
from u8co_api.co_client import DEFAULT_ROUTE
from u8co_api.co_service import remember_user
from u8co_api.co_stats_bucket import BOUNDS, HIST_COLUMNS, slot_of
from u8co_api.co_stats_capture import route_template, trust_of
from u8co_api.deps import current_caller
from u8co_api.errors import DEFAULT_HINTS, forbidden

PATH = "/metrics"
ACTION = "metrics"
CONTENT_TYPE = "text/plain; version=0.0.4; charset=utf-8"
UNCOUNTED = frozenset({"/healthz", PATH})
UNMATCHED = "unmatched"

# 错误码清单（docs/guide/errors.md）里状态码表、默认提示表没有的码。
_OTHER_CODES = """
abbrname_taken account_read_only address_code_taken address_in_use address_is_default address_name_taken
address_not_found code_auto_only code_taken code_unissued cursor_expired dept_invalid dept_required error
expect_mismatch head_corp_invoice_company home_branch_off ic_group_mismatch ic_inventory_unmapped ic_no_open_po
ic_not_configured ic_party_unmapped ic_too_many_rows idempotency_required invoice_company_invalid
invoice_company_is_default invoice_company_not_found invoice_company_taken mgmt_forbidden name_taken not_audited
not_reversible not_simulated operator_forbidden over_dispatch person_department_mismatch person_empty
person_invalid report_not_runnable stats_not_configured too_many unauthorized undo_foreign unhealthy
"""
# outcome 标签允许的错误码；桥可能给出清单之外的码，记为 other，标签个数有上限。
KNOWN_CODES = frozenset(_STATUS_BY_CODE) | frozenset(DEFAULT_HINTS) | frozenset(_OTHER_CODES.split())

# 直方图上界（秒），与调用统计同一组档位。
_LE = (*(str(bound / 1000) for bound in BOUNDS), "+Inf")

Labels = tuple[tuple[str, str], ...]
# (指标名后缀, 标签, 值)
Sample = tuple[str, Labels, float]


def outcome_of(state, status: int) -> str:
    """ok，或调用方收到的错误码（审计行的 code）。"""
    if status < 400:
        return "ok"
    code = getattr(state, "error_code", None)
    return code if code in KNOWN_CODES else "other"


class Metrics:
    """一个进程一份，挂在 app.state.metrics。"""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._in_progress = 0
        # (route, caller, outcome) → 次数
        self._requests: Counter[tuple[str, str, str]] = Counter()
        # route → (各档次数, 耗时合计毫秒)
        self._latency: dict[str, tuple[list[int], int]] = {}

    def enter(self, request: Request) -> bool:
        """请求开始。返回 False 表示这个请求不计数（也就不再调 leave）。"""
        if request.url.path in UNCOUNTED:
            return False
        with self._lock:
            self._in_progress += 1
        return True

    def leave(self, request: Request, status: int, took_ms: int) -> None:
        route = route_template(request) or UNMATCHED
        key = (route, trust_of(request.state), outcome_of(request.state, status))
        with self._lock:
            self._in_progress -= 1
            self._requests[key] += 1
            counts, total = self._latency.get(route) or ([0] * len(HIST_COLUMNS), 0)
            counts[slot_of(took_ms)] += 1
            self._latency[route] = (counts, total + took_ms)

    def render(self, bridges: Iterable[tuple[str, bool]], version: str) -> str:
        with self._lock:
            in_progress = self._in_progress
            requests = sorted(self._requests.items())
            latency = sorted((route, list(counts), total) for route, (counts, total) in self._latency.items())
        calls = [("", (("route", r), ("caller", c), ("outcome", o)), n) for (r, c, o), n in requests]
        up = [("", (("bridge", name),), int(ok)) for name, ok in bridges]
        lines = [
            *_family("u8co_api_requests_total", "counter", "接口请求数", calls),
            *_family("u8co_api_request_duration_seconds", "histogram", "请求耗时（秒）", _histogram(latency)),
            *_family("u8co_api_requests_in_progress", "gauge", "处理中的请求数", [("", (), in_progress)]),
            *_family("u8co_api_bridge_up", "gauge", "后台探测的桥是否正常（1 正常，0 异常）", up),
            *_family("u8co_api_build_info", "gauge", "版本信息", [("", (("version", version),), 1)]),
        ]
        return "".join(f"{line}\n" for line in lines)


def _histogram(latency: list[tuple[str, list[int], int]]) -> Iterator[Sample]:
    for route, counts, total_ms in latency:
        labels = (("route", route),)
        seen = 0
        for bound, count in zip(_LE, counts, strict=True):
            seen += count
            yield "_bucket", (*labels, ("le", bound)), seen
        yield "_sum", labels, total_ms / 1000
        yield "_count", labels, seen


def _family(name: str, kind: str, help_text: str, samples: Iterable[Sample]) -> Iterator[str]:
    yield f"# HELP {name} {help_text}"
    yield f"# TYPE {name} {kind}"
    for suffix, labels, value in samples:
        text = ",".join(f'{key}="{_escape(item)}"' for key, item in labels)
        yield f"{name}{suffix}{{{text}}} {value}" if text else f"{name}{suffix} {value}"


def _escape(value: str) -> str:
    return value.replace("\\", "\\\\").replace("\n", "\\n").replace('"', '\\"')


def _bridges(watch: BridgeWatch | None) -> list[tuple[str, bool]]:
    # 只读后台探测（缺省桥）最近一次的结果，抓取时不访问桥；第一次探测完成之前没有样本。
    if watch is None:
        return []
    state, _ = watch.snapshot()
    return [] if state == PENDING else [(DEFAULT_ROUTE, state == OK)]


def metrics_access(request: Request, caller: Caller = Depends(current_caller)) -> None:
    # 不占在途名额和频率名额：桥忙到限流时指标仍要能抓到。
    request.state.audit_action = ACTION
    remember_user(request)
    if not may_read_stats(caller.write, caller.read, caller.stats):
        raise forbidden("无权读取监控指标")


def metrics_reply(request: Request) -> Response:
    state = request.app.state
    text = state.metrics.render(_bridges(state.bridge_watch), request.app.version)
    return Response(text, media_type=CONTENT_TYPE)


def register_metrics(app: FastAPI) -> None:
    # 不进公开的接口文档（与 /healthz 一样）。
    app.add_api_route(
        PATH, metrics_reply, methods=["GET"], include_in_schema=False, dependencies=[Depends(metrics_access)]
    )
