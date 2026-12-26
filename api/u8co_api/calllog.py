"""每个请求一行 JSON 审计。不写令牌、口令和审批意见。

去向由 U8CO_AUDIT_LOG 决定：stdout（缺省）、stderr、off，或一个绝对路径（追加写）。
设了 U8CO_AUDIT_DIR 时，同一行另写入该目录的按日文件（calllog_files），与 U8CO_AUDIT_LOG 互不影响。
"""

from __future__ import annotations

import json
import logging
import sys
import time
from datetime import datetime, timezone, tzinfo

from fastapi import FastAPI, Request

from u8co_api.calllog_files import DEFAULT_RETENTION_DAYS, DailyFileHandler
from u8co_api.co_stats_capture import audit_fields, record_usage
from u8co_api.http import note_unexpected

_LOGGER = "u8co.audit"


class _StreamHandler(logging.Handler):
    # 每次写时再取 sys.stdout / sys.stderr，测试替换流后仍能收到。
    def __init__(self, stream_name: str) -> None:
        super().__init__()
        self._stream_name = stream_name

    def emit(self, record: logging.LogRecord) -> None:
        try:
            stream = getattr(sys, self._stream_name)
            stream.write(self.format(record) + "\n")
            stream.flush()
        except Exception:
            self.handleError(record)


def configure_audit(
    target: str = "stdout",
    audit_dir: str = "",
    retention_days: int = DEFAULT_RETENTION_DAYS,
    zone: tzinfo = timezone.utc,
) -> None:
    logger = logging.getLogger(_LOGGER)
    logger.setLevel(logging.INFO)
    logger.propagate = False
    for old in list(logger.handlers):
        logger.removeHandler(old)
        old.close()
    handlers = [_handler(target)]
    if audit_dir:
        handlers.append(DailyFileHandler(audit_dir, retention_days, zone))
    for handler in handlers:
        handler.setFormatter(logging.Formatter("%(message)s"))
        logger.addHandler(handler)


def _handler(target: str) -> logging.Handler:
    if target == "off":
        return logging.NullHandler()
    if target in ("stdout", "stderr"):
        return _StreamHandler(target)
    return logging.FileHandler(target, encoding="utf-8")


def install_audit(app: FastAPI) -> None:
    @app.middleware("http")
    async def audit_middleware(request: Request, call_next):
        started = time.perf_counter()
        status = 500
        response = None
        metrics = request.app.state.metrics
        counted = metrics.enter(request)
        try:
            response = await call_next(request)
            status = response.status_code
            return response
        except Exception:
            note_unexpected(request)
            raise
        finally:
            took = int((time.perf_counter() - started) * 1000)
            write_audit(request, status, took)
            # 调用统计（co_stats）：只写内存，出错不影响请求。
            record_usage(request, status, took, response)
            # 监控指标（metrics）：同样只写内存；不依赖调用统计库。
            if counted:
                metrics.leave(request, status, took)


def write_audit(request: Request, status: int, took_ms: int) -> None:
    payload = {
        "ts": datetime.now(timezone.utc).isoformat(),
        "caller": getattr(request.state, "caller_id", None),
        "trust": getattr(request.state, "trust_name", None),
        "endpoint": request.url.path,
        "action": getattr(request.state, "audit_action", None),
        "accs": list(getattr(request.state, "accs", []) or []),
        "took_ms": took_ms,
        "status": status,
        "user": getattr(request.state, "end_user", None),
        # 令牌的 sub（代人调用的机器调用方：user 是头里的终端用户，sub 是令牌本身的主体）。
        "sub": getattr(request.state, "token_sub", None),
        "operators": list(getattr(request.state, "operators", []) or []),
        # 写操作预演（dry_run=true，什么都没写入）为 true，其余一律 false。
        "dry_run": getattr(request.state, "dry_run", False) is True,
        # 服务这次调用的桥：default 或 routes[序号]（U8CO_BRIDGE_ROUTES_FILE）；没走到桥时为 null。
        "bridge": getattr(request.state, "bridge", None),
        # 写入分类（write_class）：单据类型或路由族（gl、arap……）与操作；读路由为 null。
        "type": getattr(request.state, "write_type", None),
        "op": getattr(request.state, "write_op", None),
        # 调桥的结果：ok 或错误码（含本服务按写入策略拒绝的码）；没走到桥也没被策略拒绝时为 null。
        "outcome": getattr(request.state, "outcome", None),
        # 非 2xx 时调用方收到的错误消息（与错误体的 message 相同，http.note_reason 统一记，最多 500 字符）；2xx 为 null。
        "reason": getattr(request.state, "audit_reason", None) if status >= 300 else None,
        # 错误体里的 error.code；没有错误体时为 null。
        "code": getattr(request.state, "error_code", None),
        # 只读例外放行：与 outcome 独立。桥返回错误或策略拒绝时仍为 true。
        "read_only_exception": getattr(request.state, "read_only_exception", False) is True,
        # 命中的只读例外种类：operator（按操作员的行）或 caller（按调用系统的行）；没有命中为 null。
        "read_only_match": getattr(request.state, "read_only_match", None),
        # 经营管理查询（co_mgmt_core）：report、fiscal_year、periods、consolidate、cache_hit；其它路由为 null。
        "mgmt": getattr(request.state, "mgmt_audit", None),
    }
    # 复合写入另记各步骤的分类 [{action, type, op}]；其它路由不写该键，保持原有审计行不变。
    compose_steps = getattr(request.state, "compose_steps", None)
    if compose_steps is not None:
        payload["steps"] = compose_steps
    # 调用方密钥被拒的原因（对外只有同一个 401）与密钥编号；其它请求不写这两个键。
    auth_reason = getattr(request.state, "auth_reason", None)
    if auth_reason is not None:
        payload["auth_reason"] = auth_reason
        payload["auth_key"] = getattr(request.state, "auth_key", None)
    # 报表路由另有 report（通用报表的报表 id）、rows（返回行数）、cache_hit；没有的键不写。
    payload.update(audit_fields(request))
    line = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
    logging.getLogger(_LOGGER).info(line)
