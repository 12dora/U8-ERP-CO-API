"""ASGI 应用。运行：u8co-api，或 uvicorn --factory u8co_api.main:create_app。"""

from __future__ import annotations

import logging
import os
import threading
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager
from dataclasses import dataclass

from fastapi import FastAPI, Request

from u8co_api.bridge_state import HealthReply
from u8co_api.bridge_watch import BridgeWatch
from u8co_api.build_info import product_version
from u8co_api.caller_keys import open_store
from u8co_api.calllog import configure_audit, install_audit
from u8co_api.co_client import PROBE_READ_TIMEOUT, BridgeRoutes, build_bridge, build_routes
from u8co_api.co_clock import set_zone
from u8co_api.co_line_cap import VOUCHER_LINES_MAX, warn_if_cap_differs
from u8co_api.co_routes import register_co_routes
from u8co_api.co_stats import build_recorder
from u8co_api.config import DEFAULT_API_HOST, Settings, load_settings, parse_zone
from u8co_api.http import UnicodeJSONResponse, install_errors
from u8co_api.jwks import JwksCache, JwksRegistry
from u8co_api.limit import Limit
from u8co_api.metrics import Metrics, register_metrics
from u8co_api.tls import load_tls
from u8co_api.trust import enabled
from u8co_api.trust_store import TrustStore
from u8co_api.winhost import utf8_stdio
from u8co_api.write_policy import load_write_policy


@dataclass
class AppDeps:
    settings: Settings | None = None
    jwks: JwksCache | JwksRegistry | None = None
    co_bridge: object | None = None
    co_routes: BridgeRoutes | None = None
    co_limit: Limit | None = None
    co_global_limit: Limit | None = None
    # /healthz 的 bridge 字段的后台探测；缺省按配置建（CO 未配置时没有）。
    bridge_watch: BridgeWatch | None = None


def create_app(deps: AppDeps | None = None) -> FastAPI:
    chosen = deps or AppDeps()
    settings = chosen.settings or load_settings()
    zone = parse_zone(settings.timezone)
    configure_audit(settings.audit_log, settings.audit_dir, settings.audit_retention_days, zone)
    set_zone(zone)
    # 公开的 /docs、/redoc、/openapi.json 关闭；文档在 /v1/openapi.json，需要令牌。
    app = FastAPI(
        title="u8co-api",
        version=product_version(),
        default_response_class=UnicodeJSONResponse,
        lifespan=_lifespan,
        docs_url=None,
        redoc_url=None,
        openapi_url=None,
    )
    _install_state(app, settings, chosen)
    install_errors(app)
    install_audit(app)
    app.add_api_route("/healthz", healthz, methods=["GET"], include_in_schema=False)
    register_metrics(app)
    register_co_routes(app)
    _warn_missing(settings)
    return app


@asynccontextmanager
async def _lifespan(app: FastAPI) -> AsyncIterator[None]:
    # 后台探测缺省桥和调用统计的落库线程，随应用启动、停止；停止时统计再落一次库。
    watch = app.state.bridge_watch
    if watch is not None:
        watch.start()
    _check_bridge_line_cap(app)
    app.state.stats.start()
    try:
        yield
    finally:
        if watch is not None:
            watch.stop()
        app.state.stats.stop()


def _check_bridge_line_cap(app: FastAPI) -> None:
    settings = app.state.settings
    bridge = app.state.co_bridge
    if not settings.enabled or not settings.configured or bridge is None:
        return
    # 守护线程探测一次桥 meta.features.max_lines，与 API 的 U8CO_MAX_LINES 不一致时记警告，不阻塞启动。
    threading.Thread(
        target=warn_if_cap_differs,
        args=(bridge, VOUCHER_LINES_MAX, PROBE_READ_TIMEOUT),
        name="u8co-line-cap-check",
        daemon=True,
    ).start()


def healthz(request: Request) -> dict:
    # 只说明进程活着，不访问桥，也不访问身份提供方：bridge 是后台线程最近一次探测缺省桥的结果。
    settings = request.app.state.settings
    body = {"ok": True, "version": request.app.version, "configured": settings.enabled and settings.configured}
    watch = request.app.state.bridge_watch
    if watch is not None:
        body["bridge"], body["bridge_checked_at"] = watch.snapshot()
    # 配了分流时只报分流桥个数：这个端点不要令牌，不列账套号。
    routed = len(request.app.state.co_routes.entries)
    if routed:
        body["bridge_routes"] = routed
    keys = request.app.state.caller_keys
    if keys is not None:
        body["caller_keys"] = keys.health()
    # 没用 OIDC 时不报。
    trust = request.app.state.trust.health()
    if trust is not None:
        body["oidc_trust"] = trust
    # 调用统计只报状态（ok、degraded），停用时不报；原因等细节见 /v1/co/health。
    state = request.app.state.stats.health()["state"]
    if state != "disabled":
        body["stats"] = state
    # HTTPS 证书 30 天内到期或已到期时才报。
    if settings.tls is not None:
        body.update(settings.tls.health())
    return body


def _install_state(app: FastAPI, settings: Settings, chosen: AppDeps) -> None:
    app.state.settings = settings
    # OIDC 信任项（运行中重读信任配置文件）与调用方密钥（U8CO_KEYS_FILE；没配时为 None），两边的 name 不能相同。
    app.state.trust = TrustStore(settings.trust_file, settings.trust)
    app.state.caller_keys = open_store(settings.keys_file, app.state.trust.names)
    if app.state.caller_keys is not None:
        app.state.trust.use_keys(app.state.caller_keys.entries)
    app.state.jwks = chosen.jwks if chosen.jwks is not None else _registry(settings)
    if isinstance(app.state.jwks, JwksRegistry):
        app.state.trust.use_retire(app.state.jwks.retire)
    app.state.co_bridge = chosen.co_bridge if chosen.co_bridge is not None else build_bridge(settings)
    # 按账套分流的桥（U8CO_BRIDGE_ROUTES_FILE）；没配时为空，所有账套走 co_bridge。
    app.state.co_routes = chosen.co_routes if chosen.co_routes is not None else build_routes(settings)
    # 写入策略（U8CO_WRITE_POLICY_FILE）；没配时为 None，写入不受限制。
    app.state.write_policy = load_write_policy(settings.write_policy_file, parse_zone(settings.timezone))
    # 每个调用方的在途上限低于全局，避免一个调用方占满桥。
    app.state.co_limit = chosen.co_limit or Limit(
        rpm=_positive(settings.rpm),
        concurrency=_positive(settings.caller_concurrency),
    )
    app.state.co_global_limit = chosen.co_global_limit or Limit(
        rpm=1_000_000,
        concurrency=_positive(settings.concurrency),
    )
    app.state.bridge_watch = _watch(app, settings, chosen.bridge_watch)
    # 调用统计（U8CO_STATS_DB）；没配时是停用的记录器。
    app.state.stats = build_recorder(settings.stats)
    # GET /metrics 的计数，只在内存里。
    app.state.metrics = Metrics()
    _prefetch(app.state.jwks)


def _watch(app: FastAPI, settings: Settings, injected: BridgeWatch | None = None) -> BridgeWatch | None:
    # 没启用或没配好时一律没有后台探测（含注入的）：/healthz 与以前完全一样，也不会去探测桥。
    if not settings.enabled or not settings.configured:
        return None
    return injected if injected is not None else BridgeWatch(lambda: _probe(app))


def _probe(app: FastAPI) -> HealthReply:
    # 每次取当前的缺省桥，不在建应用时绑定：换了桥对象也探测新的。
    bridge = app.state.co_bridge
    return bridge.health_status() if bridge is not None else HealthReply(None)


def _positive(value: int) -> int:
    if value >= 1:
        return value
    return 1


def _prefetch(keys) -> None:
    method = getattr(keys, "prefetch", None)
    if method is not None:
        method()


def _registry(settings: Settings) -> JwksRegistry:
    return JwksRegistry(tuple(item.key_source for item in enabled(settings.trust)))


def _warn_missing(settings: Settings) -> None:
    missing = settings.missing()
    if missing:
        logging.getLogger("u8co.api").warning("配置不完整，相关调用会被拒绝: %s", ", ".join(missing))


SHUTDOWN_GRACE_DEFAULT = 100


def shutdown_grace() -> int:
    """停机时等在途请求的秒数（U8CO_SHUTDOWN_GRACE，缺省 100）。不是正整数时用缺省值并记警告。

    普通请求桥最多等 75 秒，100 秒够用；要让在途的存货核算长时操作也走完，设成不小于 U8CO_BRIDGE_LONG_TIMEOUT。"""
    raw = os.environ.get("U8CO_SHUTDOWN_GRACE", "").strip()
    if raw == "":
        return SHUTDOWN_GRACE_DEFAULT
    try:
        value = int(raw)
    except ValueError:
        value = 0
    if value < 1:
        logging.getLogger("u8co.api").warning("U8CO_SHUTDOWN_GRACE 不是正整数，按 %d 秒", SHUTDOWN_GRACE_DEFAULT)
        return SHUTDOWN_GRACE_DEFAULT
    return value


def main() -> None:
    import uvicorn

    utf8_stdio()
    host = os.environ.get("U8CO_API_HOST", "").strip() or DEFAULT_API_HOST
    port = int(os.environ.get("U8CO_API_PORT", "").strip() or "8080")
    # 证书有问题时在这里就退出，不让 uvicorn 起一半。
    tls = load_tls(os.environ)
    # 停机时给在途的写操作留足时间（见 shutdown_grace）。
    uvicorn.run(
        "u8co_api.main:create_app",
        factory=True,
        host=host,
        port=port,
        timeout_graceful_shutdown=shutdown_grace(),
        **_peer_options(),
        **(tls.uvicorn_options() if tls is not None else {}),
    )


def _peer_options() -> dict:
    # 调用方密钥的来源限制按 TCP 对端判断，不采信 X-Forwarded-For；没启用密钥时保持 uvicorn 缺省。
    if os.environ.get("U8CO_KEYS_FILE", "").strip():
        return {"proxy_headers": False}
    return {}
