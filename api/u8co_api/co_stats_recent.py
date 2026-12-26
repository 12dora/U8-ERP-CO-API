"""最近失败的调用（u8co-api stats recent）：读审计按日文件，只给定位问题要的字段。

说明和提示按错误码、状态取固定文字；审计里的 reason、action 上的单据主键和请求路径可能带业务内容，一概不输出。
"""

from __future__ import annotations

import json
import re
from collections import deque
from collections.abc import Iterator
from datetime import datetime, timedelta, timezone
from pathlib import Path

from u8co_api.caller_keys_file import KeyFileError
from u8co_api.calllog_files import audit_files, audit_lines
from u8co_api.co_stats_report import Source, Window
from u8co_api.errors import default_hint

ENABLE_HINT = "审计按日文件未启用：设置 U8CO_AUDIT_DIR=<目录绝对路径> 后重启服务（Docker 部署在 .env 写 U8CO_AUDIT_DIR=/data/audit）"
_STATUS = {
    400: ("bad_request", "请求参数不对"),
    401: ("unauthorized", "访问令牌或调用方密钥无效"),
    403: ("forbidden", "没有权限或不允许这个操作"),
    404: ("not_found", "接口、单据或档案不存在"),
    409: ("conflict", "与当前状态冲突"),
    422: ("unprocessable", "请求无法执行"),
    429: ("rate_limited", "调用过于频繁或超过限额"),
    500: ("internal", "内部错误"),
    502: ("bad_gateway", "桥返回了无法处理的结果"),
    503: ("unavailable", "服务暂时不可用"),
    504: ("timeout", "处理超时"),
}
# outcome 里这几个值不是错误码。
_NOT_CODES = (None, "ok", "denied")


def failures(directory: str, source: Source, window: Window, limit: int) -> dict:
    """时间窗内状态 400 及以上的调用，新的在前，最多 limit 条。"""
    if not directory:
        raise KeyFileError(ENABLE_HINT, "audit_not_configured")
    since = window.start.replace(minute=0, second=0, microsecond=0)
    found: list[dict] = []
    try:
        # 文件名是本地日期，多取一天，再按行里的 UTC 时间筛。
        for path in audit_files(directory, since.date() - timedelta(days=1)):
            found += _newest(path, source, since, limit + 1 - len(found))
            if len(found) > limit:
                break
    except OSError as exc:
        raise KeyFileError(f"审计文件读取失败: {exc.strerror or type(exc).__name__}", "file_error") from None
    return {**window.head(), "truncated": len(found) > limit, "failures": found[:limit]}


def _newest(path: Path, source: Source, since: datetime, want: int) -> list[dict]:
    kept: deque[dict] = deque(maxlen=want)
    for row in _matching(path, source, since):
        kept.append(row)
    return list(reversed(kept))


def _matching(path: Path, source: Source, since: datetime) -> Iterator[dict]:
    for line in audit_lines(path):
        entry, when = _parse(line)
        if entry is None or when < since:
            continue
        row = _row(entry, when, source)
        if source.only is None or row["caller"] == source.only:
            yield row


def _parse(line: str) -> tuple[dict | None, datetime | None]:
    """失败的审计行和它的时间；其他行、写坏的行为 (None, None)。"""
    try:
        entry = json.loads(line)
        if not isinstance(entry.get("status"), int) or entry["status"] < 400:
            return None, None
        when = datetime.fromisoformat(entry["ts"])
        return entry, when.astimezone(timezone.utc)
    except (ValueError, TypeError, KeyError, AttributeError):
        return None, None


def _row(entry: dict, when: datetime, source: Source) -> dict:
    status = entry["status"]
    by_status, message = _STATUS.get(status, ("error", "请求失败"))
    outcome = entry.get("outcome")
    # 早先的审计行没有 code：退回 outcome，再退回按状态的通称。
    code = str(entry.get("code") or (by_status if outcome in _NOT_CODES else outcome))
    endpoint = _endpoint(entry, source)
    key_id = entry.get("auth_key")
    return {
        "time": when.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "caller": entry.get("trust") or source.identities.keys.get(key_id),
        "key_id": key_id,
        "endpoint": endpoint,
        "title": None if endpoint is None else source.title(endpoint),
        "accounts": entry.get("accs") or [],
        "operators": entry.get("operators") or [],
        "status": status,
        "code": code,
        "message": message,
        "hint": default_hint(status, code),
        "auth_reason": entry.get("auth_reason"),
    }


def _endpoint(entry: dict, source: Source) -> str | None:
    """接口标识：先按审计动作（去掉动词和单据主键），再按请求路径对路由模板；对不上为 None。"""
    action = str(entry.get("action") or "")
    name = "co:" + re.split(r"[:#]", action.removeprefix("co:"))[0]
    if name in source.catalog:
        return name
    path = "co:" + str(entry.get("endpoint") or "").removeprefix("/v1/co/")
    if path in source.catalog:
        return path
    for template in source.catalog:
        if "{" in template and re.fullmatch(re.sub(r"\\\{[^}]*\\\}", "[^/]+", re.escape(template)), path):
            return template
    return None
