"""GET /metrics：文本格式、标签、读取权限和桥状态。桥是假的。"""

from __future__ import annotations

import re
from pathlib import Path

from tests.key_support import bearer, key_client, key_row, token, write_keys_file
from tests.support import base_claims, entry, make_client
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.bridge_state import HealthReply
from u8co_api.bridge_watch import BridgeWatch
from u8co_api.co_stats_bucket import BOUNDS
from u8co_api.errors import ApiError
from u8co_api.metrics import CONTENT_TYPE, KNOWN_CODES, Metrics

_LOAD = "/v1/co/vouchers/load"
_REQUESTS = "u8co_api_requests_total"
_DURATION = "u8co_api_request_duration_seconds"
_ERRORS_DOC = Path(__file__).resolve().parents[2] / "docs" / "guide" / "errors.md"

_NAME = r"[a-zA-Z_:][a-zA-Z0-9_:]*"
_PAIR = r'[a-zA-Z_][a-zA-Z0-9_]*="(?:[^"\\\n]|\\["\\n])*"'
_SAMPLE = re.compile(rf"({_NAME})(?:\{{({_PAIR}(?:,{_PAIR})*)\}})? (\d+(?:\.\d+)?(?:e-?\d+)?)")
_META = re.compile(rf"# (HELP|TYPE) ({_NAME}) (.+)")
_SUFFIXES = {"histogram": ("_bucket", "_sum", "_count"), "counter": ("",), "gauge": ("",)}


def _parse(text: str) -> dict[tuple, float]:
    """逐行严格解析：每个指标族先 HELP 再 TYPE，样本属于当前族，不重复。键是（指标名, 标签对…）。"""
    assert text.endswith("\n")
    found: dict[tuple, float] = {}
    families: list[str] = []
    allowed: tuple[str, ...] = ()
    for line in text[:-1].split("\n"):
        meta = _META.fullmatch(line)
        if meta and meta[1] == "HELP":
            assert meta[2] not in families
            families.append(meta[2])
            allowed = ()
        elif meta:
            assert meta[2] == families[-1] and meta[3] in _SUFFIXES
            allowed = tuple(meta[2] + suffix for suffix in _SUFFIXES[meta[3]])
        else:
            sample = _SAMPLE.fullmatch(line)
            assert sample and sample[1] in allowed, line
            pairs = re.findall(_PAIR, sample[2] or "")
            key = (sample[1], *(tuple(pair[:-1].split('="', 1)) for pair in pairs))
            assert key not in found, line
            found[key] = float(sample[3])
    return found


def _scrape(client, **kwargs) -> tuple[str, dict[tuple, float]]:
    reply = client.get("/metrics", **kwargs)
    assert reply.status_code == 200, reply.text
    assert reply.headers["content-type"] == CONTENT_TYPE
    return reply.text, _parse(reply.text)


def _count(found: dict, route: str, caller: str, outcome: str) -> float:
    return found.get((_REQUESTS, ("route", route), ("caller", caller), ("outcome", outcome)), 0)


def _open(bridge: FakeBridge | None = None):
    return _client(bridge or FakeBridge(), trust=(entry(stats=True),))


def _load(client):
    return client.post(_LOAD, json=_auth(type="sale_order", id=987654))


def test_requests_are_counted_by_route_caller_and_outcome() -> None:
    bridge = FakeBridge()
    client = _open(bridge)
    assert _load(client).status_code == 200
    assert _load(client).status_code == 200
    bridge.error = ApiError(409, "u8_rejected", "U8 拒绝")
    assert _load(client).status_code == 409
    bridge.error = ApiError(409, "code_from_elsewhere", "U8 拒绝")
    assert _load(client).status_code == 409
    text, found = _scrape(client)
    assert _count(found, _LOAD, "tool", "ok") == 2
    assert _count(found, _LOAD, "tool", "u8_rejected") == 1
    assert _count(found, _LOAD, "tool", "other") == 1
    # 标签里没有账套、单据主键、令牌的客户端标识。
    for absent in ("803", "987654", "tool-a", "code_from_elsewhere"):
        assert absent not in "".join(line for line in text.split("\n") if line.startswith(_REQUESTS))


def test_unmatched_unauthenticated_and_path_parameters() -> None:
    client = _open()
    assert client.get("/v1/co/no-such-path/987654").status_code == 404
    assert client.get("/v1/co/accounts/jobs/987654", headers={"Authorization": "Bearer x"}).status_code == 401
    text, found = _scrape(client)
    assert _count(found, "unmatched", "", "not_found") == 1
    assert _count(found, "/v1/co/accounts/jobs/{id}", "", "unauthorized") == 1
    assert "987654" not in text


def test_healthz_and_metrics_are_not_counted() -> None:
    client = _open()
    client.get("/healthz")
    _scrape(client)
    _, found = _scrape(client)
    assert not [key for key in found if key[0] in (_REQUESTS, f"{_DURATION}_count")]
    assert found[("u8co_api_requests_in_progress",)] == 0


def test_duration_histogram_uses_the_statistics_buckets() -> None:
    client = _open()
    for _ in range(3):
        assert _load(client).status_code == 200
    _, found = _scrape(client)
    buckets = [(key[2][1], value) for key, value in found.items() if key[0] == f"{_DURATION}_bucket"]
    assert [le for le, _ in buckets] == [str(bound / 1000) for bound in BOUNDS] + ["+Inf"]
    values = [value for _, value in buckets]
    assert values == sorted(values) and values[-1] == 3
    assert found[(f"{_DURATION}_count", ("route", _LOAD))] == 3
    assert found[(f"{_DURATION}_sum", ("route", _LOAD))] >= 0


def test_build_info_and_not_in_public_document() -> None:
    client = _open()
    _, found = _scrape(client)
    assert found[("u8co_api_build_info", ("version", client.app.version))] == 1
    assert "/metrics" not in client.app.openapi()["paths"]


def test_access_is_the_statistics_right() -> None:
    no_token = make_client(auth=False, trust=(entry(stats=True),))
    assert no_token.get("/metrics").status_code == 401
    without = make_client(claims=base_claims(u8co_write=True))
    assert without.get("/metrics").status_code == 403
    no_read_or_write = make_client(claims=base_claims(), trust=(entry(stats=True),))
    assert no_read_or_write.get("/metrics").status_code == 403
    reader = make_client(claims=base_claims(u8co_read=True), trust=(entry(stats=True),))
    assert reader.get("/metrics").status_code == 200


def test_caller_key_with_stats_reads_metrics_without_statistics_database(tmp_path: Path) -> None:
    path = write_keys_file(tmp_path / "keys.json", key_row(stats=True))
    client = key_client(path)
    assert client.app.state.settings.stats is None
    _, found = _scrape(client, headers=bearer(token()))
    assert found[("u8co_api_requests_in_progress",)] == 0


def test_bridge_up_comes_from_the_background_probe_without_a_new_call() -> None:
    bridge = FakeBridge()
    client = _open(bridge)
    replies = [HealthReply(200), HealthReply(503)]
    asked: list[int] = []

    def probe() -> HealthReply:
        asked.append(1)
        return replies[len(asked) - 1]

    watch = BridgeWatch(probe)
    client.app.state.bridge_watch = watch
    key = ("u8co_api_bridge_up", ("bridge", "default"))
    assert key not in _scrape(client)[1]
    watch.refresh()
    assert _scrape(client)[1][key] == 1
    watch.refresh()
    assert _scrape(client)[1][key] == 0
    assert len(asked) == 2 and bridge.calls == []


def test_label_values_are_escaped() -> None:
    text = Metrics().render([('a"b\\c\nd', True)], "1.0")
    assert 'u8co_api_bridge_up{bridge="a\\"b\\\\c\\nd"} 1\n' in text
    _parse(text)


def test_every_documented_error_code_is_a_known_outcome() -> None:
    table = _ERRORS_DOC.read_text(encoding="utf-8").split("## 错误码表")[1].split("## 桥与 API")[0]
    rows = [line.split("|")[2] for line in table.split("\n") if re.match(r"\| [0-9]{3}", line)]
    documented = {code for cell in rows for code in re.findall(r"`([a-z][a-z0-9_]*)`", cell)}
    assert documented and documented <= KNOWN_CODES, sorted(documented - KNOWN_CODES)
