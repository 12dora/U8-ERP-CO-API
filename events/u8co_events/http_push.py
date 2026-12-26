"""HTTP 推送：每个事件一次 POST，按 Standard Webhooks（standardwebhooks.com，对称签名 v1）签名。

应答 2xx 即送达；其他结果一律抛 PublishError，由出箱循环重发。这里不重试、不跳过，也不记投递状态。
连接只在完整收到 2xx 应答后留给下一个事件，对方关掉后下一次发送前重开。不跟随重定向，不使用系统代理。
"""

from __future__ import annotations

import base64
import hashlib
import hmac
import http.client
import select
import ssl
import time
import urllib.parse
from collections.abc import Sequence
from datetime import datetime
from importlib.metadata import PackageNotFoundError, version
from pathlib import Path

from u8co_events.config import ConfigError, PushConf, read_secret
from u8co_events.diff import Scope, event_id, payload_text, utc_text
from u8co_events.publisher import DeliveryUnknown, PublishError
from u8co_events.state import OutboxRow

_SECRET_PREFIX = "whsec_"
_KEY_MIN, _KEY_MAX = 24, 64
# 响应正文用不到；一次读不完就关掉连接。
_DRAIN_LIMIT = 65536
# 连接、TLS、超时和协议错误。错误文字可能带地址或对方返回的内容，只取类名。
_NET_ERRORS = (OSError, http.client.HTTPException, ValueError)


def user_agent() -> str:
    try:
        number = version("u8co-events")
    except PackageNotFoundError:
        number = "0.0.0"
    return f"u8co-events/{number}"


def sign(key: bytes, message_id: str, timestamp: str, body: bytes) -> str:
    """webhook-signature 的值：v1,base64(HMAC-SHA256(密钥, "id.时间戳.正文"))。"""
    content = f"{message_id}.{timestamp}.".encode() + body
    return "v1," + base64.b64encode(hmac.new(key, content, hashlib.sha256).digest()).decode("ascii")


def load_key(secret_file: str) -> bytes:
    """签名密钥文件：whsec_ 加 24 到 64 个随机字节的 base64。"""
    secret = read_secret(secret_file)
    key = b""
    if secret.startswith(_SECRET_PREFIX):
        try:
            key = base64.b64decode(secret.removeprefix(_SECRET_PREFIX), validate=True)
        except ValueError:
            key = b""
    if not _KEY_MIN <= len(key) <= _KEY_MAX:
        raise ConfigError(f"push.secret_file 的内容必须是 whsec_ 加 {_KEY_MIN} 到 {_KEY_MAX} 个随机字节的 base64")
    return key


def tls_context(ca_file: str) -> ssl.SSLContext:
    """校验对方证书。ca_file 非空时只信任其中的根证书，空串用系统的根证书。"""
    try:
        return ssl.create_default_context(cafile=str(Path(ca_file).expanduser()) if ca_file else None)
    except (OSError, ValueError):
        raise ConfigError(f"无法读取 CA 证书文件 {ca_file}（须为 PEM）") from None


def _connection(conf: PushConf, context: ssl.SSLContext) -> tuple[http.client.HTTPConnection, str]:
    """（连接对象，请求行里的路径和查询串）。连接在第一次发送时才建立。"""
    parts = urllib.parse.urlsplit(conf.url)
    target = (parts.path or "/") + ("?" + parts.query if parts.query else "")
    # 端口总是显式给出：不给时 http.client 会把 IPv6 地址里的冒号当端口分隔符。
    if parts.scheme == "https":
        conn = http.client.HTTPSConnection(
            parts.hostname, parts.port or 443, timeout=conf.timeout_seconds, context=context
        )
        return conn, target
    return http.client.HTTPConnection(parts.hostname, parts.port or 80, timeout=conf.timeout_seconds), target


class HttpPushPublisher:
    """构造时读密钥和 CA 文件，不发任何请求。"""

    def __init__(self, conf: PushConf) -> None:
        self._key = load_key(conf.secret_file)
        self._conn, self._target = _connection(conf, tls_context(conf.ca_file))
        self._agent = user_agent()

    def publish(self, rows: Sequence[OutboxRow]) -> None:
        for row in rows:
            self._post(row)

    def _headers(self, message_id: str, body: bytes) -> dict[str, str]:
        timestamp = str(int(time.time()))
        return {
            "Content-Type": "application/json; charset=utf-8",
            "User-Agent": self._agent,
            "webhook-id": message_id,
            "webhook-timestamp": timestamp,
            "webhook-signature": sign(self._key, message_id, timestamp, body),
        }

    def _post(self, row: OutboxRow) -> None:
        body = row.payload.encode("utf-8")
        self._drop_if_closed()
        try:
            self._conn.request("POST", self._target, body, self._headers(row.event_id, body))
        except _NET_ERRORS as exc:
            self._conn.close()
            raise PublishError(f"HTTP 推送失败：{type(exc).__name__}") from None
        try:
            response = self._conn.getresponse()
        except _NET_ERRORS as exc:
            self._conn.close()
            raise DeliveryUnknown(f"HTTP 推送失败：{type(exc).__name__}") from None
        if not 200 <= response.status < 300:
            # 后面可能还有应答（如 103 之后的最终应答），这条连接不能再用，否则下一个事件会读到它。
            self._discard(response)
            raise PublishError(f"HTTP 推送失败：状态码 {response.status}")
        self._drain(response)

    def _drop_if_closed(self) -> None:
        # 上一次的响应已经读完，空闲连接上可读只能是对方关了连接（或发来了多余数据），换新连接。
        sock = self._conn.sock
        if sock is not None and select.select([sock], [], [], 0)[0]:
            self._conn.close()

    def _drain(self, response: http.client.HTTPResponse) -> None:
        """读掉响应正文以便复用连接：只读一次（最多等一个超时），读不完就关连接。

        状态码已经拿到，正文不改变投递结果，也不能让投递一直等着：分块的正文要读好几次才知道有没有读完，直接关连接。
        """
        try:
            if not response.chunked:
                response.read1(_DRAIN_LIMIT)
            if response.isclosed() and not response.length:
                return
        except _NET_ERRORS:
            pass
        self._discard(response)

    def _discard(self, response: http.client.HTTPResponse) -> None:
        response.close()
        self._conn.close()

    def warnings(self) -> list[str]:
        return []

    def close(self) -> None:
        self._conn.close()


def ping_row(account: str, now: datetime) -> OutboxRow:
    """push-test 发的事件：信封与其他事件相同，type=test、kind=ping，不来自 U8，不进出箱。"""
    scope = Scope(account, "test", utc_text(now))
    # 每次的指纹不同，接收方不会把两次测试当成同一个事件。
    ufts = str(time.time_ns())
    ident = event_id(scope, 0, "ping", ufts)
    event = {
        "event_id": ident,
        "account": account,
        "type": scope.type,
        "id": 0,
        "code": None,
        "kind": "ping",
        "ufts": ufts,
        "detected_at": scope.detected_at,
        "prev": None,
        "curr": None,
    }
    return OutboxRow(0, ident, account, scope.type, "ping", 0, payload_text(event))
