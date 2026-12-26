"""CoBridge.health_status：带签名的健康检查、时限和回答的读取。连接对象替成桩，不开套接字。"""

from __future__ import annotations

import http.client
import json
import socket
import threading
import time
from datetime import datetime, timezone

import pytest
from tests.test_co_gate import _HEX
from u8co_api import co_client
from u8co_api.bridge_state import UNREACHABLE, state_of
from u8co_api.bridge_watch import BridgeWatch, Timing
from u8co_api.co_client import CLIENT_NAME, HEALTH_WATCH_TIMEOUT, WATCH_NAME, CoBridge
from u8co_api.co_crypto import SignedRequest, derive_keys, sign

_NOW = datetime(2026, 11, 28, 1, 2, 3, tzinfo=timezone.utc)


class _Sock:
    def __init__(self) -> None:
        self.timeouts: list[float] = []
        self.shut = threading.Event()

    def settimeout(self, value: float) -> None:
        self.timeouts.append(value)

    def shutdown(self, _how: int) -> None:
        self.shut.set()


class _Response:
    def __init__(self, status: int, body: bytes) -> None:
        self.status, self.body = status, body

    def read(self, limit: int) -> bytes:
        return self.body[:limit]

    def getheader(self, name: str) -> str | None:
        return "Thu, 01 Jan 2026 00:00:00 GMT" if name == "Date" else None


class _Conn:
    def __init__(
        self, status: int | None = 200, fail: BaseException | None = None, hang: bool = False, body: bytes = b"{}"
    ) -> None:
        self.body = body
        self.status, self.fail, self.hang = status, fail, hang
        self.sock: _Sock | None = None
        self.requests: list[tuple[str, str, dict]] = []
        self.closed = False
        self.connect_timeout: float | None = None

    def connect(self) -> None:
        if self.fail is not None:
            raise self.fail
        self.sock = _Sock()

    def request(self, method: str, path: str, body: object = None, headers: dict | None = None) -> None:
        assert body is None
        self.requests.append((method, path, dict(headers or {})))

    def getresponse(self) -> _Response:
        if self.hang:
            assert self.sock is not None and self.sock.shut.wait(3)
            raise http.client.RemoteDisconnected("closed")
        assert self.status is not None
        return _Response(self.status, self.body)

    def close(self) -> None:
        self.closed = True


def _bridge_with(monkeypatch: pytest.MonkeyPatch, conn: _Conn) -> CoBridge:
    def fake(_parts: object, connect: float = 5.0) -> _Conn:
        conn.connect_timeout = connect
        return conn

    monkeypatch.setattr(co_client, "_connection", fake)
    return CoBridge("http://127.0.0.1:9/u8co", _HEX, timeout=90)


@pytest.mark.parametrize("status", (200, 503, 404, 500))
def test_health_status_is_a_signed_request_with_the_client_name(monkeypatch: pytest.MonkeyPatch, status: int) -> None:
    conn = _Conn(status)
    reply = _bridge_with(monkeypatch, conn).health_status()
    assert (reply.status, reply.auth) == (status, None)
    assert reply.skew is not None and reply.skew > 0
    ((method, path, headers),) = conn.requests
    assert (method, path) == ("GET", "/u8co/v1/health")
    assert headers["Connection"] == "close"
    signed = SignedRequest(method, path, b"", headers["X-U8co-Ts"], headers["X-U8co-Nonce"])
    assert headers["X-U8co-Sig"] == sign(derive_keys(_HEX)[0], signed)
    assert headers["X-U8co-Client"] == WATCH_NAME == CLIENT_NAME + "/watch"
    assert CLIENT_NAME.startswith("u8co-api/") and "+" not in CLIENT_NAME
    assert conn.closed and conn.connect_timeout == HEALTH_WATCH_TIMEOUT
    assert conn.sock is not None and 0 < conn.sock.timeouts[0] <= HEALTH_WATCH_TIMEOUT


@pytest.mark.parametrize(
    ("body", "auth"),
    (
        (b'{"auth":true}', True),
        (b'{"auth":false}', False),
        (b'{"auth":"no"}', None),
        (json.dumps({"pad": "x" * 70000, "auth": False}).encode(), False),
    ),
    # 用例名会写进环境变量，Windows 上不能超过 32767 个字符。
    ids=("accepted", "refused", "not-a-flag", "long-body"),
)
def test_health_status_reads_auth(monkeypatch: pytest.MonkeyPatch, body: bytes, auth: object) -> None:
    assert _bridge_with(monkeypatch, _Conn(body=body)).health_status().auth is auth


@pytest.mark.parametrize("body", (b"x", b"[]", b'{"ok":true,"auth"'))
def test_an_incomplete_health_reply_is_not_an_older_bridge(monkeypatch: pytest.MonkeyPatch, body: bytes) -> None:
    reply = _bridge_with(monkeypatch, _Conn(body=body)).health_status()
    assert reply.status is None and state_of(reply) == UNREACHABLE


@pytest.mark.parametrize(
    "fail", (ConnectionRefusedError("x"), TimeoutError("t"), socket.gaierror("dns"), http.client.BadStatusLine("x"))
)
def test_health_status_is_none_when_the_connection_fails(monkeypatch: pytest.MonkeyPatch, fail: BaseException) -> None:
    conn = _Conn(fail=fail)
    assert _bridge_with(monkeypatch, conn).health_status().status is None
    assert conn.closed


def test_health_status_has_an_elapsed_deadline_for_a_stalled_response(monkeypatch: pytest.MonkeyPatch) -> None:
    conn = _Conn(hang=True)
    started = time.monotonic()
    assert _bridge_with(monkeypatch, conn).health_status(timeout=0.05).status is None
    assert time.monotonic() - started < 2
    assert conn.closed and conn.sock is not None and conn.sock.shut.is_set()


def test_health_status_does_not_send_the_get_after_a_late_connect(monkeypatch: pytest.MonkeyPatch) -> None:
    class Slow(_Conn):
        def connect(self) -> None:
            time.sleep(0.15)  # 解析、建连超过截止时刻才连上
            super().connect()

    conn = Slow()
    assert _bridge_with(monkeypatch, conn).health_status(timeout=0.05).status is None
    assert conn.requests == [] and conn.closed


def test_health_status_is_none_for_a_bad_bridge_address(monkeypatch: pytest.MonkeyPatch) -> None:
    from u8co_api.errors import unavailable

    def refuse(_parts: object, connect: float = 5.0) -> _Conn:
        raise unavailable("端口无效")

    monkeypatch.setattr(co_client, "_connection", refuse)
    assert CoBridge("http://127.0.0.1:9/u8co", _HEX, timeout=90).health_status().status is None


def test_a_connection_phase_stall_is_bounded_by_the_watch_deadline(monkeypatch: pytest.MonkeyPatch) -> None:
    gate = threading.Event()

    class Hung(_Conn):
        def connect(self) -> None:
            assert gate.wait(5)  # 解析、建连卡住：套接字还没建，计时器关不到它
            raise OSError("late")

    conn = Hung()
    bridge = _bridge_with(monkeypatch, conn)
    watch = BridgeWatch(lambda: bridge.health_status(timeout=0.05), now=lambda: _NOW, timing=Timing(probe_deadline=0.2))
    started = time.monotonic()
    watch.refresh()
    assert time.monotonic() - started < 2
    assert watch.snapshot()[0] == "unreachable"
    watch.refresh()  # 卡住的探测还在：不再起新的连接
    assert conn.connect_timeout == 0.05 and watch.snapshot()[0] == "unreachable"
    gate.set()
    box = watch._outstanding
    assert box is not None and box.thread is not None
    box.thread.join(3)
    assert conn.closed
