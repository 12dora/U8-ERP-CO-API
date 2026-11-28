"""/healthz 的 bridge 字段：后台探测缺省桥的健康检查（200 ok、503 unhealthy、其余 unreachable）。探测函数注入。"""

from __future__ import annotations

import http.client
import socket
import threading
import time
from datetime import datetime, timedelta, timezone

import pytest
from fastapi.testclient import TestClient
from tests.support import make_client, settings, static_jwks
from tests.test_co_gate import _HEX, _LOCAL, FakeBridge
from u8co_api import bridge_watch, co_client
from u8co_api.bridge_watch import PENDING, BridgeWatch, Timing, state_of
from u8co_api.co_client import HEALTH_WATCH_TIMEOUT, CoBridge
from u8co_api.main import AppDeps, _probe, create_app

_NOW = datetime(2026, 11, 28, 1, 2, 3, tzinfo=timezone.utc)


def _watch(*answers: object, interval: float = 30.0) -> tuple[BridgeWatch, list[int]]:
    queue = list(answers)
    asked: list[int] = []

    def probe() -> int | None:
        asked.append(1)
        item = queue.pop(0) if len(queue) > 1 else queue[0]
        if isinstance(item, BaseException):
            raise item
        return item

    return BridgeWatch(probe, now=lambda: _NOW, timing=Timing(interval=interval)), asked


def _app(watch: BridgeWatch) -> TestClient:
    deps = AppDeps(
        settings=settings(enabled=True, bridge_secret=_HEX, bridge_url=_LOCAL, accounts=("803",)),
        jwks=static_jwks(),
        co_bridge=FakeBridge(),
        bridge_watch=watch,
    )
    return TestClient(create_app(deps))


def _wait(watch: BridgeWatch, want: str, seconds: float = 3.0) -> None:
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if watch.snapshot()[0] == want:
            return
        time.sleep(0.01)
    raise AssertionError(f"bridge 没有变成 {want}：{watch.snapshot()}")


@pytest.mark.parametrize(
    ("status", "state"),
    (
        (200, "ok"),
        (503, "unhealthy"),
        (404, "unreachable"),
        (500, "unreachable"),
        (401, "unreachable"),
        (None, "unreachable"),
    ),
)
def test_state_of_maps_the_http_status(status: int | None, state: str) -> None:
    assert state_of(status) == state


def test_refresh_records_state_and_utc_time() -> None:
    watch, _ = _watch(200, 503, None)
    assert watch.snapshot() == (PENDING, None)
    watch.refresh()
    assert watch.snapshot() == ("ok", "2026-11-28T01:02:03Z")
    watch.refresh()
    assert watch.snapshot()[0] == "unhealthy"
    watch.refresh()
    assert watch.snapshot()[0] == "unreachable"


def test_a_failing_probe_is_unreachable_and_never_raises() -> None:
    watch, _ = _watch(RuntimeError("boom"))
    watch.refresh()
    assert watch.snapshot() == ("unreachable", "2026-11-28T01:02:03Z")


def test_local_time_zone_is_converted_to_utc() -> None:
    plus8 = datetime(2026, 11, 28, 9, 2, 3, tzinfo=timezone(timedelta(hours=8)))
    watch = BridgeWatch(lambda: 200, now=lambda: plus8)
    watch.refresh()
    assert watch.snapshot()[1] == "2026-11-28T01:02:03Z"


def test_thread_refreshes_until_stopped() -> None:
    watch, asked = _watch(200, interval=0.01)
    watch.start()
    try:
        _wait(watch, "ok")
        end = time.monotonic() + 3
        while len(asked) < 3 and time.monotonic() < end:
            time.sleep(0.01)
        assert len(asked) >= 3
    finally:
        watch.stop()
    seen = len(asked)
    time.sleep(0.05)
    assert len(asked) == seen


def test_start_twice_runs_one_thread() -> None:
    watch, _ = _watch(200, interval=0.01)
    watch.start()
    first = watch._worker
    watch.start()
    assert watch._worker is first
    watch.stop()
    assert watch._worker is None


def test_a_clock_failure_does_not_kill_the_worker() -> None:
    calls: list[int] = []

    def clock() -> datetime:
        calls.append(1)
        if len(calls) == 1:
            raise RuntimeError("clock")
        return _NOW

    watch = BridgeWatch(lambda: 200, now=clock, timing=Timing(interval=0.01))
    watch.refresh()  # 不抛出，这一轮不发布
    assert watch.snapshot() == (PENDING, None)
    watch.start()
    try:
        _wait(watch, "ok")
        assert watch._worker is not None and watch._worker.thread.is_alive()
    finally:
        watch.stop()


class _Stalled:
    """第一次探测卡住直到放行，放行后回 503；之后每次等 proceed（默认已放行）再回 200。"""

    def __init__(self) -> None:
        self.entered = threading.Event()
        self.release = threading.Event()
        self.proceed = threading.Event()
        self.proceed.set()
        self.lock = threading.Lock()
        self.count = 0

    def __call__(self) -> int:
        with self.lock:
            self.count += 1
            first = self.count == 1
        if not first:
            assert self.proceed.wait(5)
            return 200
        self.entered.set()
        assert self.release.wait(5)
        return 503


def _states_until(watch: BridgeWatch, want: str, seconds: float = 3.0) -> set[str]:
    seen: set[str] = set()
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        state = watch.snapshot()[0]
        seen.add(state)
        if state == want:
            return seen
        time.sleep(0.005)
    raise AssertionError(f"bridge 没有变成 {want}：{seen}")


def test_a_stalled_probe_is_unreachable_after_the_deadline_and_never_doubled() -> None:
    probe = _Stalled()
    watch = BridgeWatch(probe, now=lambda: _NOW, timing=Timing(interval=0.01, probe_deadline=0.05))
    started = time.monotonic()
    watch.refresh()
    assert time.monotonic() - started < 2
    assert watch.snapshot() == ("unreachable", "2026-11-28T01:02:03Z")
    # 上一个探测还没退出：不再起新的，直接记 unreachable
    watch.refresh()
    watch.refresh()
    assert probe.count == 1 and watch.snapshot()[0] == "unreachable"
    probe.release.set()
    box = watch._outstanding
    assert box is not None and box.thread is not None
    box.thread.join(3)
    watch.refresh()  # 迟到的 503 已被丢弃；退出之后才起新的探测
    assert (probe.count, watch.snapshot()[0]) == (2, "ok")


def test_stop_then_restart_with_a_stalled_probe_never_publishes_the_stale_result() -> None:
    probe = _Stalled()
    probe.proceed.clear()  # 替换线程的成功发布先挡住，直到旧探测退出并核对过快照
    watch = BridgeWatch(probe, now=lambda: _NOW, timing=Timing(interval=0.01, probe_deadline=0.05))
    watch.start()
    assert probe.entered.wait(3)
    watch.stop()
    assert watch._worker is None
    watch.start()
    assert watch._worker is not None
    assert probe.count == 1  # 只有一个在途探测
    probe.release.set()
    box = watch._outstanding
    assert box is not None and box.thread is not None
    box.thread.join(3)
    assert not box.thread.is_alive()
    assert watch.snapshot()[0] in (PENDING, "unreachable")  # 迟到的 503 没有被发布
    probe.proceed.set()
    seen = _states_until(watch, "ok")
    assert "unhealthy" not in seen
    watch.stop()
    assert watch._worker is None and watch._retiring == []


def test_a_worker_that_does_not_stop_stays_tracked_until_it_exits() -> None:
    probe = _Stalled()
    probe.proceed.clear()
    watch = BridgeWatch(probe, now=lambda: _NOW, timing=Timing(interval=0.01, join_timeout=0.05, probe_deadline=5.0))
    watch.start()
    old = watch._worker
    assert old is not None and probe.entered.wait(3)
    watch.stop()  # 工作线程还卡在等探测：记进 _retiring，信号已置位
    assert watch._worker is None and watch._retiring == [old] and old.stop.is_set()
    assert watch.snapshot() == (PENDING, None)
    watch.start()
    new = watch._worker
    assert new is not None and new is not old and watch._retiring == [old]
    probe.release.set()
    old.thread.join(3)
    assert not old.thread.is_alive()
    assert watch.snapshot()[0] in (PENDING, "unreachable")  # 旧线程已退出，它手里的 503 没有发布
    probe.proceed.set()
    seen = _states_until(watch, "ok")
    assert "unhealthy" not in seen
    watch.stop()
    assert watch._retiring == [] and not new.thread.is_alive()


def test_a_result_that_completes_after_the_deadline_is_rejected_even_when_the_thread_has_exited() -> None:
    # 探测线程在等待结束之后、存活检查之前完成：完成时刻晚于绝对截止时刻，结果不能发布
    def clock() -> float:
        return 200.0 if threading.current_thread().name == "u8co-bridge-probe" else 100.0

    watch = BridgeWatch(lambda: 200, now=lambda: _NOW, clock=clock, timing=Timing(probe_deadline=3.0))
    watch.refresh()
    assert watch.snapshot() == ("unreachable", "2026-11-28T01:02:03Z")
    box = watch._outstanding
    assert box is not None and box.thread is not None and not box.thread.is_alive()
    assert box.done_at == 200.0 and box.state == "ok"


def test_a_result_that_completes_before_the_deadline_is_published() -> None:
    watch = BridgeWatch(lambda: 503, now=lambda: _NOW, clock=lambda: 100.0, timing=Timing(probe_deadline=3.0))
    watch.refresh()
    assert watch.snapshot() == ("unhealthy", "2026-11-28T01:02:03Z")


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


def test_start_after_a_clean_stop_and_stop_without_start() -> None:
    watch, _ = _watch(200, interval=0.01)
    watch.stop()
    watch.start()
    first = watch._worker
    watch.stop()
    assert watch._worker is None and first is not None and not first.thread.is_alive() and watch._retiring == []
    watch.start()
    assert watch._worker is not None and watch._worker is not first
    watch.stop()


# ---- /healthz ----


def test_healthz_is_pending_before_the_first_probe_and_never_probes_itself() -> None:
    watch, asked = _watch(200)
    reply = _app(watch).get("/healthz")
    assert reply.status_code == 200
    assert reply.json() == {"ok": True, "configured": True, "bridge": "pending", "bridge_checked_at": None}
    assert asked == []


@pytest.mark.parametrize(
    ("status", "state"), ((200, "ok"), (503, "unhealthy"), (None, "unreachable"), (502, "unreachable"))
)
def test_healthz_reports_the_last_probe_with_http_200(status: int | None, state: str) -> None:
    watch, _ = _watch(status, interval=60.0)
    with _app(watch) as client:
        _wait(watch, state)
        reply = client.get("/healthz")
    assert reply.status_code == 200
    stamp = "2026-11-28T01:02:03Z"
    assert reply.json() == {"ok": True, "configured": True, "bridge": state, "bridge_checked_at": stamp}


def test_healthz_follows_the_bridge_without_a_token_or_account_numbers() -> None:
    watch, _ = _watch(200, 503, interval=0.02)
    with _app(watch) as client:
        _wait(watch, "unhealthy")
        body = client.get("/healthz").json()
    assert body["bridge"] == "unhealthy"
    assert set(body) == {"ok", "configured", "bridge", "bridge_checked_at"}


def test_healthz_keeps_bridge_routes_next_to_the_bridge_state() -> None:
    from u8co_api.co_client import BridgeRoutes

    watch, _ = _watch(200)
    client = _app(watch)
    client.app.state.co_routes = BridgeRoutes((("routes[0]", ("801",), FakeBridge()),))
    assert client.get("/healthz").json() == {
        "ok": True,
        "configured": True,
        "bridge_routes": 1,
        "bridge": "pending",
        "bridge_checked_at": None,
    }


def test_not_configured_has_no_bridge_field() -> None:
    client = make_client(auth=False)
    assert client.app.state.bridge_watch is None
    assert client.get("/healthz").json() == {"ok": True, "configured": False}
    plain = TestClient(create_app(AppDeps(settings=settings(enabled=False), jwks=static_jwks())))
    assert plain.get("/healthz").json() == {"ok": True, "configured": False}


def test_default_watch_probes_the_current_bridge_object() -> None:
    class Probed(FakeBridge):
        def health_status(self) -> int:
            return 503

    configured = settings(enabled=True, bridge_secret=_HEX, bridge_url=_LOCAL, accounts=("803",))
    client = TestClient(create_app(AppDeps(settings=configured, jwks=static_jwks())))
    watch = client.app.state.bridge_watch
    assert isinstance(watch, BridgeWatch)
    client.app.state.co_bridge = Probed()
    assert _probe(client.app) == 503
    client.app.state.co_bridge = FakeBridge()  # 没有 health_status：探测失败按 unreachable
    watch.refresh()
    assert watch.snapshot()[0] == "unreachable"
    client.app.state.co_bridge = None
    assert _probe(client.app) is None


def test_lifespan_starts_and_stops_the_watch() -> None:
    watch, asked = _watch(200, interval=0.01)
    with _app(watch):
        _wait(watch, "ok")
    seen = len(asked)
    time.sleep(0.05)
    assert len(asked) == seen
    assert watch._worker is None


def test_an_injected_watch_is_ignored_when_unconfigured() -> None:
    watch, asked = _watch(200, interval=0.01)
    for flags in ({"enabled": False}, {"enabled": True, "bridge_secret": ""}):
        configured = {"bridge_secret": _HEX, "bridge_url": _LOCAL, "accounts": ("803",), **flags}
        deps = AppDeps(settings=settings(**configured), jwks=static_jwks(), bridge_watch=watch)
        with TestClient(create_app(deps)) as client:
            assert client.app.state.bridge_watch is None
            time.sleep(0.05)
            assert client.get("/healthz").json() == {"ok": True, "configured": False}
    assert asked == [] and watch._worker is None


def test_interval_is_thirty_seconds() -> None:
    assert bridge_watch.INTERVAL == 30.0
    assert HEALTH_WATCH_TIMEOUT == 3.0


# ---- CoBridge.health_status（连接对象替成桩，不开套接字） ----


class _Sock:
    def __init__(self) -> None:
        self.timeouts: list[float] = []
        self.shut = threading.Event()

    def settimeout(self, value: float) -> None:
        self.timeouts.append(value)

    def shutdown(self, _how: int) -> None:
        self.shut.set()


class _Response:
    def __init__(self, status: int) -> None:
        self.status = status

    def read(self, *_args: object) -> bytes:
        raise AssertionError("健康探测不读响应体")


class _Conn:
    def __init__(self, status: int | None = 200, fail: BaseException | None = None, hang: bool = False) -> None:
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
        return _Response(self.status)

    def close(self) -> None:
        self.closed = True


def _bridge_with(monkeypatch: pytest.MonkeyPatch, conn: _Conn) -> CoBridge:
    def fake(_parts: object, connect: float = 5.0) -> _Conn:
        conn.connect_timeout = connect
        return conn

    monkeypatch.setattr(co_client, "_connection", fake)
    return CoBridge("http://127.0.0.1:9/u8co", _HEX, timeout=90)


@pytest.mark.parametrize("status", (200, 503, 404, 500))
def test_health_status_returns_the_raw_http_status_unsigned(monkeypatch: pytest.MonkeyPatch, status: int) -> None:
    conn = _Conn(status)
    assert _bridge_with(monkeypatch, conn).health_status() == status
    (method, path, headers), = conn.requests
    assert (method, path) == ("GET", "/u8co/v1/health")
    assert headers["Connection"] == "close"
    assert not any(key.lower().startswith("x-u8co") for key in headers)
    assert conn.closed and conn.connect_timeout == HEALTH_WATCH_TIMEOUT
    assert conn.sock is not None and 0 < conn.sock.timeouts[0] <= HEALTH_WATCH_TIMEOUT


@pytest.mark.parametrize("fail", (ConnectionRefusedError("x"), TimeoutError("t"), socket.gaierror("dns"), http.client.BadStatusLine("x")))
def test_health_status_is_none_when_the_connection_fails(monkeypatch: pytest.MonkeyPatch, fail: BaseException) -> None:
    conn = _Conn(fail=fail)
    assert _bridge_with(monkeypatch, conn).health_status() is None
    assert conn.closed


def test_health_status_has_an_elapsed_deadline_for_a_stalled_response(monkeypatch: pytest.MonkeyPatch) -> None:
    conn = _Conn(hang=True)
    started = time.monotonic()
    assert _bridge_with(monkeypatch, conn).health_status(timeout=0.05) is None
    assert time.monotonic() - started < 2
    assert conn.closed and conn.sock is not None and conn.sock.shut.is_set()


def test_health_status_does_not_send_the_get_after_a_late_connect(monkeypatch: pytest.MonkeyPatch) -> None:
    class Slow(_Conn):
        def connect(self) -> None:
            time.sleep(0.15)  # 解析、建连超过截止时刻才连上
            super().connect()

    conn = Slow()
    assert _bridge_with(monkeypatch, conn).health_status(timeout=0.05) is None
    assert conn.requests == [] and conn.closed


def test_health_status_is_none_for_a_bad_bridge_address(monkeypatch: pytest.MonkeyPatch) -> None:
    from u8co_api.errors import unavailable

    def refuse(_parts: object, connect: float = 5.0) -> _Conn:
        raise unavailable("端口无效")

    monkeypatch.setattr(co_client, "_connection", refuse)
    assert CoBridge("http://127.0.0.1:9/u8co", _HEX, timeout=90).health_status() is None
