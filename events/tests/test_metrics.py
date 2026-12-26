"""GET /metrics：文本格式、发布计数、出箱和轮询延迟。离线：不连桥、不连 Redis。"""

from __future__ import annotations

import re
import urllib.error
import urllib.request
from datetime import UTC, datetime, timedelta

import pytest
from u8co_events import health, metrics
from u8co_events.diff import Scope
from u8co_events.outbox import ALERT_AFTER, OutboxLoop
from u8co_events.state import Store

from fakes_pub import make_config, make_event

T0 = datetime(2026, 9, 28, 1, 0, 0, tzinfo=UTC)

_NAME = r"[a-zA-Z_:][a-zA-Z0-9_:]*"
_PAIR = r'[a-zA-Z_][a-zA-Z0-9_]*="(?:[^"\\\n]|\\["\\n])*"'
_SAMPLE = re.compile(rf"({_NAME})(?:\{{({_PAIR}(?:,{_PAIR})*)\}})? (\d+(?:\.\d+)?(?:e-?\d+)?)")
_META = re.compile(rf"# (HELP|TYPE) ({_NAME}) (.+)")


def _parse(text: str) -> dict[tuple, float]:
    """逐行严格解析：每个指标族先 HELP 再 TYPE，样本属于当前族，不重复。键是（指标名, 标签对…）。"""
    assert text.endswith("\n")
    found: dict[tuple, float] = {}
    families: list[str] = []
    typed = ""
    for line in text[:-1].split("\n"):
        meta = _META.fullmatch(line)
        if meta and meta[1] == "HELP":
            assert meta[2] not in families
            families.append(meta[2])
            typed = ""
        elif meta:
            assert meta[2] == families[-1] and meta[3] in ("counter", "gauge")
            typed = meta[2]
        else:
            sample = _SAMPLE.fullmatch(line)
            assert sample and sample[1] == typed, line
            pairs = re.findall(_PAIR, sample[2] or "")
            key = (sample[1], *(tuple(pair[:-1].split('="', 1)) for pair in pairs))
            assert key not in found, line
            found[key] = float(sample[3])
    return found


class _Publisher:
    def __init__(self) -> None:
        self.fail = False

    def publish(self, rows) -> None:
        if self.fail:
            raise ConnectionError("connection reset")


def _state(path: str) -> Store:
    store = Store(path)
    store.register("999", "sale_order")
    store.register("999", "purchase_order")
    scope = Scope("999", "sale_order", "2026-09-28T01:00:00Z")
    store.commit_cycle(scope, "6000", [], [make_event(1, "5000")])
    return store


def _get(server, path: str = "/metrics"):
    url = f"http://127.0.0.1:{server.server_address[1]}{path}"
    with urllib.request.urlopen(url, timeout=5) as reply:
        return reply.status, reply.headers["Content-Type"], reply.read().decode("utf-8")


def test_http_metrics_follow_the_publish_loop(tmp_path):
    cfg = make_config(
        str(tmp_path / "s.sqlite3"),
        accounts=[{"acc": "999", "operator_file": "/nonexistent/op.json", "types": ["sale_order", "purchase_order"]}],
    )
    store = _state(cfg.state_path)
    publisher = _Publisher()
    loop = OutboxLoop(store, publisher, 10, 0.0)
    holder: list[OutboxLoop] = []
    monitor = health.Monitor(cfg, now=lambda: T0 + timedelta(seconds=90))
    server = health.bind("127.0.0.1:0")
    health.start_server(server, monitor, cfg.state_path, lambda: holder[0] if holder else None)
    try:
        status, content_type, text = _get(server)
        assert (status, content_type) == (200, metrics.CONTENT_TYPE)
        before = _parse(text)
        assert before[("u8co_events_published_total",)] == 0
        assert before[("u8co_events_outbox_events",)] == 1
        assert before[("u8co_events_outbox_blocked",)] == 0
        # 只有成功轮询过的类型有延迟样本。
        ages = {key[1:]: value for key, value in before.items() if key[0] == "u8co_events_poll_age_seconds"}
        assert ages == {(("account", "999"), ("type", "sale_order")): 90}

        holder.append(loop)
        publisher.fail = True
        for _ in range(ALERT_AFTER):
            with pytest.raises(ConnectionError):
                loop.drain_once()
            # 发布线程在 run_forever 里累加失败次数。
            loop.failures += 1
        blocked = _parse(_get(server)[2])
        assert blocked[("u8co_events_outbox_blocked",)] == 1
        assert blocked[("u8co_events_publish_failures_total",)] == ALERT_AFTER

        publisher.fail = False
        loop.drain_all()
        after = _parse(_get(server)[2])
        assert after[("u8co_events_published_total",)] == 1
        assert after[("u8co_events_outbox_events",)] == 0
        assert after[("u8co_events_outbox_blocked",)] == 0
        # /status、/healthz 照旧是 JSON。
        assert _get(server, "/status")[1].startswith("application/json")
    finally:
        health.stop_server(server)
        store.close()


def test_metrics_on_missing_db_is_503_and_creates_nothing(tmp_path):
    cfg = make_config(str(tmp_path / "missing.sqlite3"))
    server = health.bind("127.0.0.1:0")
    health.start_server(server, health.Monitor(cfg), cfg.state_path)
    try:
        with pytest.raises(urllib.error.HTTPError) as caught:
            _get(server)
        assert caught.value.code == 503
    finally:
        health.stop_server(server)
    assert not (tmp_path / "missing.sqlite3").exists()


def test_label_values_are_escaped():
    rows = [{"account": "999", "type": 'a"b\\c\nd', "lag_seconds": 1.5}]
    text = metrics.render(rows, 0, None)
    assert 'type="a\\"b\\\\c\\nd"} 1.5\n' in text
    _parse(text)
