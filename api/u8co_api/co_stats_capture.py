"""调用统计的采集：路由把报表 id、行数、缓存命中、桥耗时分解记在 request.state，审计中间件在请求结束时取走。

request.state 上的属性：stats_report、stats_rows、stats_cache_hit、stats_timing
（{login_wait_ms, getsql_ms, read_ms}）。路由用 note_stats 写；/v1/co/reports/* 的行数等由 note_reply 统一补上，
各报表路由不用写代码。统计的任何问题都不影响请求。
"""

from __future__ import annotations

import logging
import re

from u8co_api.co_stats_bucket import Sample

REPORT_PREFIX = "co:reports/"
UAP_RUN = "co:reports/uap/run"
PATH_PREFIX = "/v1/co/"
TIMING_KEYS = ("login_wait_ms", "getsql_ms", "read_ms")

# UAP 报表 id 的写法：XX[__]名称，或 GUID。请求里只有这两种写法才在调桥之前记下，其它写法（菜单编码、任意串）不记。
_UAP_ID = re.compile(
    r"(?:[A-Z]{2}\[__\][^\x00-\x1f\x7f]{1,150}"
    r"|[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12})\Z"
)
_ACC = re.compile(r"[0-9]{3}\Z")
_TEXT_MAX = 200
# 单个数值的上限，防止异常值让累计列溢出。
_NUMBER_MAX = 10**12


def note_stats(request, *, report=None, rows=None, cache_hit=None, timing=None) -> None:
    """记下本次请求的统计信息；为 None 的项不改动已记的值。"""
    values = {"stats_report": report, "stats_rows": rows, "stats_cache_hit": cache_hit, "stats_timing": timing}
    for name, value in values.items():
        if value is not None:
            setattr(request.state, name, value)


def note_request(request, action: str, body: object) -> None:
    """调桥之前：通用报表按请求里的报表 id 记名，超时或失败的调用也能算到这张报表上。"""
    if action != UAP_RUN:
        return
    report = getattr(body, "report", None)
    if isinstance(report, str) and _UAP_ID.fullmatch(report):
        note_stats(request, report=report)


def note_failure(request, status: int) -> None:
    """调桥失败：这时请求里的报表 id 还没经桥确认。4xx（429 除外）撤掉，统计和审计行都不记，免得任意串进库；
    429 和 5xx 保留，超时或失败仍算到这张报表上。"""
    if 400 <= status < 500 and status != 429:
        request.state.stats_report = None


def note_reply(request, action: str, reply: object) -> None:
    """报表路由拿到结果之后：行数取 items 或 rows 的条数，另记 cache_hit、timing；通用报表以桥返回的 report.id 为准。
    路由自己记过的行数、缓存命中和耗时不覆盖。"""
    if not action.startswith(REPORT_PREFIX) or not isinstance(reply, dict):
        return
    state = request.state
    hit = reply.get("cache_hit")
    timing = reply.get("timing")
    note_stats(
        request,
        report=_reply_report(reply) if action == UAP_RUN else None,
        rows=None if hasattr(state, "stats_rows") else _reply_rows(reply),
        cache_hit=hit if isinstance(hit, bool) and not hasattr(state, "stats_cache_hit") else None,
        timing=timing if isinstance(timing, dict) and not hasattr(state, "stats_timing") else None,
    )


def _reply_rows(reply: dict) -> int | None:
    for key in ("items", "rows"):
        found = reply.get(key)
        if isinstance(found, list):
            return len(found)
    return None


def _reply_report(reply: dict) -> str | None:
    report = reply.get("report")
    found = report.get("id") if isinstance(report, dict) else None
    return found if isinstance(found, str) and found else None


def audit_fields(request) -> dict:
    """审计行里追加的 report、rows、cache_hit：记过哪个给哪个。"""
    state = request.state
    found = {
        "report": _text(getattr(state, "stats_report", None)) or None,
        "rows": _number(getattr(state, "stats_rows", None)),
        "cache_hit": _flag(getattr(state, "stats_cache_hit", None)),
    }
    return {key: value for key, value in found.items() if value is not None}


def record_usage(request, status: int, took_ms: int, response: object) -> None:
    """请求结束时记一笔。只写内存；任何异常只记日志。"""
    recorder = getattr(request.app.state, "stats", None)
    if recorder is None or not recorder.enabled:
        return
    try:
        sample = sample_of(request, status, took_ms, _length(response))
        if sample is not None:
            recorder.record(sample)
    except Exception:
        logging.getLogger("u8co.api").warning("调用统计记录失败", exc_info=True)


def sample_of(request, status: int, took_ms: int, size: int) -> Sample | None:
    """只统计匹配到的 /v1/co 路由；endpoint 取路由模板（不含单据主键等），其余字段取审计行用的同一批值。"""
    endpoint = _endpoint(request)
    if endpoint is None:
        return None
    state = request.state
    return Sample(
        endpoint=endpoint,
        status=status,
        took_ms=max(0, took_ms),
        caller=caller_of(state),
        account=_account(getattr(state, "accs", None)),
        report=_text(getattr(state, "stats_report", None)),
        rows=_number(getattr(state, "stats_rows", None)) or 0,
        size=size,
        cache_hit=_flag(getattr(state, "stats_cache_hit", None)) is True,
        timing=_timing(getattr(state, "stats_timing", None)),
    )


def route_template(request) -> str:
    """匹配到的路由模板（路径参数保持 {名}）；没匹配到为空串。"""
    path = getattr(request.scope.get("route"), "path", "")
    return path if isinstance(path, str) else ""


def trust_of(state) -> str:
    """认证通过的信任项或调用方密钥的 name；没有通过认证为空串。"""
    return _text(getattr(state, "trust_name", None) or "")


def _endpoint(request) -> str | None:
    path = route_template(request)
    if not path.startswith(PATH_PREFIX):
        return None
    # 路径参数保持 {名} 原样，不代入实际值：单据主键、编码进不了统计。
    return _text("co:" + path.removeprefix(PATH_PREFIX))


def caller_of(state) -> str:
    """调用系统：信任项 name；令牌的客户端标识与 sub 不同（是应用而不是个人）时记「name/客户端」。
    客户端标识取自 sub 的令牌只记 name，统计里不留个人标识。"""
    trust = trust_of(state)
    client = getattr(state, "caller_id", None) or ""
    if client in ("", "unknown", getattr(state, "token_sub", None)):
        return trust
    return _text(f"{trust}/{client}")


def _account(accs: object) -> str:
    # 一次请求涉及多个账套时记成一个键（升序、逗号分隔），调用次数不重复计。
    if not isinstance(accs, (list, tuple)):
        return ""
    found = sorted({item for item in accs if isinstance(item, str) and _ACC.fullmatch(item)})
    return _text(",".join(found))


def _text(value: object) -> str:
    # 去掉不能编码的字符（SQLite 写不进孤立代理项），截长。
    if not isinstance(value, str):
        return ""
    return value[:_TEXT_MAX].encode("utf-8", "replace").decode("utf-8")


def _number(value: object) -> int | None:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    if not 0 <= value <= _NUMBER_MAX:
        return None
    return round(value)


def _flag(value: object) -> bool | None:
    return value if isinstance(value, bool) else None


def _timing(value: object) -> tuple[int, int, int] | None:
    if not isinstance(value, dict):
        return None
    login, getsql, read = (_number(value.get(key)) for key in TIMING_KEYS)
    if login is None or getsql is None or read is None:
        return None
    return login, getsql, read


def _length(response: object) -> int:
    headers = getattr(response, "headers", None)
    raw = headers.get("content-length") if headers is not None else None
    return int(raw) if isinstance(raw, str) and raw.isdecimal() else 0
