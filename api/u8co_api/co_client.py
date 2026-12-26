"""Sync client for the Windows U8 CO bridge. The operator password stays in memory."""

from __future__ import annotations

import http.client
import json
import re
import socket
import threading
import time
import urllib.parse
from collections.abc import Callable, Iterable
from typing import Any

from u8co_api.bridge_state import HealthReply, skew_of, state_of
from u8co_api.build_info import product_version
from u8co_api.co_bridge import _AfterSend, to_api_error, transport_error
from u8co_api.co_crypto import auth_headers, body_bytes, derive_keys, encrypt_password, fresh_signed
from u8co_api.config import Settings, bridge_url_problem
from u8co_api.errors import ApiError, bad_request, unavailable

# 成功响应可能是整张单据或一页列表，最多读 8 MiB（与桥的上限一致）。错误响应仍只读 64 KiB。
_OK_LIMIT = 8 * 1024 * 1024
_ERROR_LIMIT = 65536
_CONNECT_TIMEOUT = 5.0
# 长时操作：存货核算记账、期末处理、存货核算期初记账（openings/post module=ia），以及经过存货核算的月末结账（module=ia 或 through）。
# 桥对这些路由等 iaCommandSeconds（缺省 900）+ 60 秒，读取超时用 U8CO_BRIDGE_LONG_TIMEOUT。
LONG_ROUTES = frozenset({"/v1/ia/post", "/v1/ia/period_end"})
PERIODS_CLOSE = "/v1/periods/close"
OPENINGS_POST = "/v1/openings/post"
# 通用报表运行：桥的时间预算缺省 60 秒，另有登录和排队，读取超时不低于 UAP_RUN_TIMEOUT。
UAP_RUN = "/v1/reports/uap/run"
UAP_RUN_TIMEOUT = 150.0
# 账套维护同步预演：需暂存约万行 UA_HoldAuth 并在单事务内回滚，读取超时不低于 ACCOUNT_DRY_RUN_TIMEOUT。
ACCOUNT_DRY_RUN_TIMEOUT = 300.0
# 分流桥健康探测的读取超时（秒）。缺省桥的健康检查仍用 U8CO_BRIDGE_TIMEOUT。
PROBE_READ_TIMEOUT = 8.0
# 后台刷新 /healthz 的 bridge 字段时探测缺省桥的总时限（秒）。
HEALTH_WATCH_TIMEOUT = 3.0
HEALTH_PATH = "/v1/health"
# 桥记进审计日志的程序名和版本，只许 [A-Za-z0-9./_-]。
CLIENT_NAME = "u8co-api/" + re.sub(r"[^A-Za-z0-9._-]", "-", product_version())
# 定时探测另带后缀：桥据此知道这台计算机应当一直有请求（co/bridge/src/Peers.cs）。
WATCH_NAME = CLIENT_NAME + "/watch"


def is_long_call(path: str, payload: dict) -> bool:
    if path in LONG_ROUTES:
        return True
    if path == OPENINGS_POST:
        return payload.get("module") == "ia"
    return path == PERIODS_CLOSE and (payload.get("module") == "ia" or payload.get("through") is True)


class CoBridge:
    def __init__(self, base_url: str, secret_hex: str, timeout: float = 90, long_timeout: float = 1000) -> None:
        self._parts = _base(base_url)
        self._timeout = timeout
        self._long_timeout = max(long_timeout, timeout)
        self._k_mac, self._k_enc = derive_keys(secret_hex)
        self._k_acct_mac: bytes | None = None

    def set_account_ops_secret(self, secret_hex: str) -> None:
        """为 /v1/accounts/* 维护路由设置独立 HMAC 密钥（对应桥 accountOps.secretFile）。"""
        self._k_acct_mac = derive_keys(secret_hex)[0] if secret_hex else None

    def health(self) -> dict[str, Any]:
        return self._health(None)

    def probe(self) -> dict[str, Any]:
        """分流桥的健康探测：读取超时 PROBE_READ_TIMEOUT 秒（建连仍是 5 秒），某个桥卡住时拖不住整个健康检查。"""
        return self._health(PROBE_READ_TIMEOUT)

    def _health(self, timeout: float | None) -> dict[str, Any]:
        # 健康检查没有写操作。任何失败都是 503，不用 outcome_unknown。
        # 桥对健康检查不因签名改变状态码，只在 auth 里给结论（旧版桥不给），这里换成 bridge，取值同 /healthz。
        try:
            reply = self._roundtrip("GET", HEALTH_PATH, None, timeout=timeout)
            reply["bridge"] = state_of(HealthReply(200, reply.pop("auth", None)))
            return reply
        except ApiError as exc:
            if exc.status == 503:
                raise
            raise unavailable(exc.message) from exc

    def meta(self, timeout: float | None = None) -> dict[str, Any]:
        # 字段元数据：要签名，但不带账套和口令，桥不登录 U8。请求体固定为 {}。
        return self._roundtrip("POST", "/v1/meta", body_bytes({}), timeout=timeout)

    def compat_status(self, detail: bool = False) -> dict[str, Any]:
        # 兼容性自检状态：同 meta，签名、不带账套和口令、不登录 U8；请求体只有可选的 detail。
        return self._roundtrip("POST", "/v1/compat/status", body_bytes({"detail": True} if detail else {}))

    def account_sets(self, accounts: list[str], timeout: float | None = None) -> dict[str, Any]:
        # 账套清单：同 meta，签名、不带口令、不登录 U8。
        return self._roundtrip("POST", "/v1/meta/accounts", body_bytes({"accounts": accounts}), timeout=timeout)

    def check_operations(self, payload: dict[str, Any]) -> dict[str, Any]:
        # 写入操作的权限自检：同 meta，签名、不带口令、不登录 U8。
        return self._roundtrip("POST", "/v1/perm/check_operations", body_bytes(payload))

    def account_post(self, suffix: str, payload: dict[str, Any]) -> dict[str, Any]:
        # 测试账套维护写路由：必须使用专用 accountOps 密钥签名，不带 U8 操作员口令；同步预演放大读超时避免超时占锁。
        timeout = max(self._timeout, ACCOUNT_DRY_RUN_TIMEOUT) if payload.get("dry_run") is True else self._timeout
        return self._account_roundtrip("POST", suffix, body_bytes(payload), timeout=timeout)

    def account_get(self, suffix: str) -> dict[str, Any]:
        # 测试账套维护只读路由（列表、任务状态）：GET + 专用 accountOps 密钥签名，不传口令。
        return self._account_roundtrip("GET", suffix, None, timeout=self._timeout)

    def _account_roundtrip(self, method: str, suffix: str, body: bytes | None, timeout: float) -> dict[str, Any]:
        if self._k_acct_mac is None:
            err = unavailable("账套维护专用桥签名密钥未配置")
            err.hint = "未配置 U8CO_ACCOUNT_OPS_SECRET_FILE"
            raise err
        path = "/u8co" + (suffix if suffix.startswith("/") else "/" + suffix)
        headers = {"Accept": "application/json"}
        if body is not None:
            headers["Content-Type"] = "application/json; charset=utf-8"
        headers.update(auth_headers(self._k_acct_mac, fresh_signed(method, path, body or b"")))
        status, raw, *extra = self._send(method, path, body, headers, timeout)
        return _finish(status, raw, *extra)

    def settings_fingerprint(self, acc: str, query: dict[str, Any] | None = None) -> dict[str, Any]:
        # 账套设置指纹：GET + HMAC 签名覆盖含查询串的 RawUrl，不传口令、不登录 U8。
        pairs: list[tuple[str, str]] = [("acc", acc)]
        if query and query.get("detail"):
            pairs.append(("detail", "1"))
            if query.get("part"):
                pairs.append(("part", str(query["part"])))
            if query.get("offset") is not None:
                pairs.append(("offset", str(query["offset"])))
            if query.get("limit") is not None:
                pairs.append(("limit", str(query["limit"])))
        qs = urllib.parse.urlencode(pairs)
        return self._roundtrip("GET", f"/v1/meta/settings_fingerprint?{qs}", None)

    def health_status(self, timeout: float = HEALTH_WATCH_TIMEOUT) -> HealthReply:
        """带签名的 GET /u8co/v1/health；连不上、超时或中断时 status 为 None。
        200 而内容不完整或不是 JSON 对象时也算没有应答；整个探测（建连、发送、读响应）最多 timeout 秒，
        不是每次读写各 timeout 秒：到点由计时器关掉套接字，卡在慢响应上也退得出来。
        建连阶段（解析、connect）的计时器只是尽力而为：套接字建好之前关不到它，
        所以连上后先核对截止时刻，已过就不再发 GET。
        健康检查失败本身（503）不是错误。"""
        try:
            conn = _connection(self._parts, timeout)
        except ApiError as exc:
            return HealthReply(None, error=exc.message)
        timer = threading.Timer(timeout, _abort, (conn,))
        timer.daemon = True
        timer.start()
        started = time.monotonic()
        try:
            conn.connect()
            remaining = timeout - (time.monotonic() - started)
            if remaining <= 0:
                raise TimeoutError
            _arm_read(conn, max(remaining, 0.05))
            path = "/u8co" + HEALTH_PATH
            headers = {**self._headers("GET", path, None), "X-U8co-Client": WATCH_NAME, "Connection": "close"}
            conn.request("GET", path, headers=headers)
            response = conn.getresponse()
            body = _object(response.status, response.read(_limit(response.status) + 1))
            if time.monotonic() - started > timeout:
                raise TimeoutError
            if body is None and response.status == 200:
                return HealthReply(None, error="健康检查的应答不完整或不是 CO 桥的内容")
            auth = (body or {}).get("auth")
            return HealthReply(response.status, auth if isinstance(auth, bool) else None, skew_of(response.getheader("Date")))
        except (http.client.HTTPException, TimeoutError, OSError) as exc:
            return HealthReply(None, error=type(exc).__name__)
        finally:
            timer.cancel()
            conn.close()

    def call(self, path: str, payload: dict) -> dict[str, Any]:
        password = payload.get("password")
        if not isinstance(password, str):
            raise bad_request("缺少操作员口令")
        sealed = _sealed(payload, encrypt_password(self._k_enc, password))
        timeout = self._long_timeout if is_long_call(path, payload) else self._timeout
        if path == UAP_RUN:
            timeout = max(timeout, UAP_RUN_TIMEOUT)
        return self._roundtrip("POST", path, body_bytes(sealed), timeout=timeout)

    def _headers(self, method: str, path: str, body: bytes | None) -> dict[str, str]:
        headers = {"Accept": "application/json", "X-U8co-Client": CLIENT_NAME}
        if body is not None:
            headers["Content-Type"] = "application/json; charset=utf-8"
        headers.update(auth_headers(self._k_mac, fresh_signed(method, path, body or b"")))
        return headers

    def _roundtrip(self, method: str, suffix: str, body: bytes | None, timeout: float | None = None) -> dict[str, Any]:
        path = "/u8co" + (suffix if suffix.startswith("/") else "/" + suffix)
        status, raw, *extra = self._send(method, path, body, self._headers(method, path, body), timeout or self._timeout)
        return _finish(status, raw, *extra, bridge_path=suffix)

    def _send(
        self, method: str, path: str, body: bytes | None, headers: dict[str, str], timeout: float
    ) -> tuple[int, bytes, str | None]:
        # 建连最多 5 秒（超时设得更短时不超过它）。连上之后才按读取超时等桥：桥自己大约等 75 秒，长时操作等 iaCommandSeconds + 60 秒。
        conn = _connection(self._parts, min(_CONNECT_TIMEOUT, timeout))
        sent = False
        try:
            conn.connect()
            _arm_read(conn, timeout)
            sent = True
            conn.request(method, path, body=body, headers=headers)
            response = conn.getresponse()
            raw = response.read(_limit(response.status) + 1)
            return response.status, raw, response.getheader("Retry-After")
        except (http.client.HTTPException, TimeoutError, OSError) as exc:
            failure = _AfterSend() if sent else exc
            raise transport_error(failure) from exc
        finally:
            conn.close()


def build_bridge(settings: Settings) -> CoBridge | None:
    if not settings.enabled or not settings.configured:
        return None
    bridge = CoBridge(settings.bridge_url, settings.bridge_secret, settings.bridge_timeout, settings.bridge_long_timeout)
    if settings.account_ops_secret:
        bridge.set_account_ops_secret(settings.account_ops_secret)
    return bridge


DEFAULT_ROUTE = "default"


def route_name(index: int) -> str:
    """分流桥在审计行和健康检查里的名字，序号与 U8CO_BRIDGE_ROUTES_FILE 里 routes 的下标一致。"""
    return f"routes[{index}]"


class BridgeRoutes:
    """按账套分流的桥。entries 按分流文件的顺序，每项是（路由名，账套号，桥）。为空时所有账套走缺省桥。"""

    def __init__(self, entries: tuple[tuple[str, tuple[str, ...], Any], ...] = ()) -> None:
        self.entries = entries
        self._by_acc = {acc: (name, bridge) for name, accounts, bridge in entries for acc in accounts}

    def pick(self, acc: str) -> tuple[str, Any] | None:
        return self._by_acc.get(acc)

    def bridge_for(self, acc: str, default: Any) -> Any:
        routed = self.pick(acc)
        return default if routed is None else routed[1]


def group_by_bridge(accounts: Iterable[str], pick: Callable[[str], Any]) -> list[tuple[Any, list[str]]]:
    """按服务各账套的桥分组（分流文件），保持首次出现的顺序。"""
    groups: dict[int, tuple[Any, list[str]]] = {}
    for acc in accounts:
        bridge = pick(acc)
        groups.setdefault(id(bridge), (bridge, []))[1].append(acc)
    return list(groups.values())


def build_routes(settings: Settings) -> BridgeRoutes:
    # 缺省桥没配好时整个 CO 接口都是 503，分流桥也不建。每个分流桥各自一套密钥派生，超时不写就沿用缺省桥的。
    if not settings.enabled or not settings.configured:
        return BridgeRoutes()
    entries = []
    for index, route in enumerate(settings.bridge_routes):
        timeout = route.timeout or settings.bridge_timeout
        bridge = CoBridge(route.url, route.secret, timeout, max(settings.bridge_long_timeout, timeout))
        entries.append((route_name(index), route.accounts, bridge))
    return BridgeRoutes(tuple(entries))


def _base(base_url: str) -> urllib.parse.SplitResult:
    parts = urllib.parse.urlsplit(base_url.rstrip("/"))
    problem = bridge_url_problem(parts)
    if problem:
        raise ValueError(problem)
    return parts


def _connection(parts: urllib.parse.SplitResult, connect: float = _CONNECT_TIMEOUT) -> http.client.HTTPConnection:
    # http.client 不走 http_proxy，也不会改写 X-U8co-* 的大小写。
    port = _port(parts)
    host = parts.hostname or ""
    if parts.scheme == "https":
        return http.client.HTTPSConnection(host, port, timeout=connect)
    return http.client.HTTPConnection(host, port, timeout=connect)


def _port(parts: urllib.parse.SplitResult) -> int:
    try:
        found = parts.port
    except ValueError as exc:
        raise unavailable("CO 桥地址的端口无效") from exc
    if found is None:
        return 443 if parts.scheme == "https" else 80
    if found < 1 or found > 65535:
        raise unavailable("CO 桥地址的端口无效")
    return found


def _arm_read(conn: http.client.HTTPConnection, timeout: float) -> None:
    sock = conn.sock
    if sock is not None:
        sock.settimeout(timeout)


def _abort(conn: http.client.HTTPConnection) -> None:
    # 探测超时：关掉底层套接字，阻塞中的读写立刻出错返回。
    sock = conn.sock
    if sock is None:
        return
    try:
        sock.shutdown(socket.SHUT_RDWR)
    except OSError:
        pass


def _sealed(payload: dict, password_enc: str) -> dict[str, object]:
    sealed: dict[str, object] = {}
    for key, value in payload.items():
        if key == "password":
            sealed["password_enc"] = password_enc
            continue
        sealed[key] = value
    return sealed


def _finish(status: int, raw: bytes, retry_header: str | None = None, *, bridge_path: str | None = None) -> dict[str, Any]:
    parsed = _object(status, raw)
    if parsed is not None and status == 200 and parsed.get("ok") is True:
        return parsed
    raise to_api_error(status, parsed, retry_header, bridge_path=bridge_path)


def _object(status: int, raw: bytes) -> dict[str, Any] | None:
    if len(raw) > _limit(status) or _redirect(status):
        return None
    try:
        parsed = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return None
    if isinstance(parsed, dict):
        return parsed
    return None


def _limit(status: int) -> int:
    if 200 <= status < 300:
        return _OK_LIMIT
    return _ERROR_LIMIT


def _redirect(status: int) -> bool:
    return status >= 300 and status < 400
