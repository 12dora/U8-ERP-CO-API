"""调用统计路由：GET stats/usage、stats/candidates。只读本服务自己的统计库，不访问桥。注册见 co_routes._co_router。

权限只认信任项的 stats: true（co_access.STATS），读、写、经营管理权限都不代替它。
"""

from __future__ import annotations

import logging
import sqlite3
from collections.abc import Callable
from typing import Annotated

from fastapi import APIRouter, Depends, Query, Request

from u8co_api.auth import Caller, caller_key
from u8co_api.co_access import access_note, access_of, may_read_stats
from u8co_api.co_models_stats import (
    CANDIDATES_HELP,
    CANDIDATES_SUMMARY,
    USAGE_HELP,
    USAGE_SUMMARY,
    CoStatsCandidatesOut,
    CoStatsUsageOut,
    StatsCandidatesQuery,
    StatsUsageQuery,
)
from u8co_api.co_service import remember_user
from u8co_api.co_stats import StatsRecorder
from u8co_api.co_stats_query import candidates, hour_range, usage
from u8co_api.co_stats_store import StatsStore
from u8co_api.deps import current_caller
from u8co_api.errors import forbidden, not_found, unavailable

TAG_STATS = "调用统计"
USAGE_ACTION = "co:stats/usage"
CANDIDATES_ACTION = "co:stats/candidates"


def stats_slot(action: str):
    # 权限检查后占在途名额（与业务路由共用）。桥没配好也能查统计。
    def slot(request: Request, caller: Caller = Depends(current_caller)):
        request.state.audit_action = action
        remember_user(request)
        if not request.app.state.settings.enabled:
            raise not_found("CO 接口未启用")
        if not may_read_stats(caller.write, caller.read, caller.stats):
            raise forbidden("无权查询调用统计")
        state = request.app.state
        with state.co_global_limit.slot("co"):
            with state.co_limit.slot(caller_key(caller)):
                yield

    return slot


def stats_usage(request: Request, query: Annotated[StatsUsageQuery, Query()]) -> dict:
    recorder = _recorder(request)
    hours = hour_range(query.from_, query.to, recorder.clock())
    only = {name: value for name, value in (("endpoint", query.endpoint), ("report", query.report)) if value}
    return _read(recorder, lambda store: usage(store, hours, query.group_by, only))


def stats_candidates(request: Request, query: Annotated[StatsCandidatesQuery, Query()]) -> dict:
    recorder = _recorder(request)
    rule = (query.days, query.min_daily_calls, query.min_p95_ms)
    return _read(recorder, lambda store: candidates(store, recorder.clock(), rule))


def _recorder(request: Request) -> StatsRecorder:
    recorder = request.app.state.stats
    if not recorder.enabled:
        raise not_found("调用统计未启用", "stats_not_configured")
    return recorder


def _read(recorder: StatsRecorder, fetch: Callable[[StatsStore], dict]) -> dict:
    # 先把内存里的数据落库，查到的是当前值；落不进去时照样查库里已有的，writer 里看得到状态。
    recorder.flush()
    try:
        body = fetch(recorder.store)
    except sqlite3.Error as exc:
        logging.getLogger("u8co.api").warning("调用统计库读取失败: %s", type(exc).__name__)
        raise unavailable("统计库读取失败") from exc
    body["writer"] = recorder.health()
    return body


_ROUTES = (
    ("/v1/co/stats/usage", stats_usage, CoStatsUsageOut, USAGE_SUMMARY, USAGE_HELP, "coStatsUsage", USAGE_ACTION),
    (
        "/v1/co/stats/candidates",
        stats_candidates,
        CoStatsCandidatesOut,
        CANDIDATES_SUMMARY,
        CANDIDATES_HELP,
        "coStatsCandidates",
        CANDIDATES_ACTION,
    ),
)


def register_stats(router: APIRouter, errors: dict) -> None:
    for path, endpoint, model, summary, help_text, operation_id, action in _ROUTES:
        router.add_api_route(
            path,
            endpoint,
            methods=["GET"],
            response_model=model,
            responses=errors,
            summary=summary,
            description=help_text + access_note(action),
            tags=[TAG_STATS],
            operation_id=operation_id,
            dependencies=[Depends(stats_slot(action))],
            openapi_extra={"x-u8co-access": access_of(action)},
        )
