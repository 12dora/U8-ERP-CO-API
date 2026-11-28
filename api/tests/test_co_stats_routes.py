"""调用统计接进接口：请求采集、审计行、stats/* 的权限和响应、健康检查。桥是假的。"""

from __future__ import annotations

import json
import sqlite3
from contextlib import closing
from pathlib import Path

import pytest
from tests.support import audit_line, base_claims, entry, make_client
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_stats_bucket import Sample
from u8co_api.co_stats_config import StatsConfig
from u8co_api.errors import ApiError

_GL = "/v1/co/reports/gl_balance"
_RUN = "/v1/co/reports/uap/run"
_USAGE = "/v1/co/stats/usage"
_CANDIDATES = "/v1/co/stats/candidates"
_REPORT = "SA[__]示例报表"
_GUID = "00000000-0000-4000-8000-00000000000a"
_TIMING = {"login_wait_ms": 4, "getsql_ms": 300, "read_ms": 20}
_REPLIES = {
    "/v1/reports/gl_balance": {"ok": True, "items": [{"code": "801"}, {"code": "802"}]},
    "/v1/reports/uap/run": {
        "ok": True,
        "report": {"id": _REPORT},
        "columns": [{"name": "cDefine1", "type": "string"}],
        "rows": [["a"], ["b"], ["c"]],
        "total": 3,
        "next": None,
        "cache_hit": True,
        "timing": _TIMING,
    },
}


class _Bridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        reply = super().call(path, payload)
        return _REPLIES.get(path, reply)


def _gl(**extra) -> dict:
    return _auth(period_from=1, period_to=8, **extra)


def _open(tmp_path: Path, bridge: FakeBridge | None = None, claims: dict | None = None, db: Path | None = None):
    return _client(
        bridge or _Bridge(),
        claims=claims,
        trust=(entry(stats=True),),
        stats=StatsConfig(db=str(db or tmp_path / "stats.db")),
    )


def _items(client, **params) -> dict:
    reply = client.get(_USAGE, params=params)
    assert reply.status_code == 200, reply.text
    return {item["key"]: item for item in reply.json()["items"]}


def test_calls_are_counted_by_endpoint_caller_and_account(tmp_path: Path) -> None:
    client = _open(tmp_path)
    for _ in range(2):
        assert client.post(_GL, json=_gl()).status_code == 200
    assert client.post("/v1/co/vouchers/load", json=_auth(type="sale_order", id=987654)).status_code == 200
    found = _items(client)
    gl = found["co:reports/gl_balance"]
    assert (gl["count"], gl["rows"], gl["errors_4xx"], gl["errors_5xx"], gl["cache_hits"]) == (2, 4, 0, 0, 0)
    assert gl["bytes"] > 0 and gl["p95_ms"] is not None
    # 接口按路由名记，不带单据主键或动作后缀。
    assert found["co:vouchers/load"]["count"] == 1 and found["co:vouchers/load"]["rows"] == 0
    assert _items(client, group_by="caller")["tool/tool-a"]["count"] >= 3
    assert _items(client, group_by="account")["803"]["count"] == 3
    only = client.get(_USAGE, params={"endpoint": "co:reports/gl_balance", "group_by": "account"}).json()
    assert only["total"]["count"] == 2 and only["writer"]["state"] == "ok"
    assert only["from"] <= only["to"]


def test_uap_run_records_report_cache_and_bridge_timing(tmp_path: Path, capsys) -> None:
    client = _open(tmp_path)
    assert client.post(_RUN, json=_auth(report="SA040405_01")).status_code == 200
    row = audit_line(capsys.readouterr().out, _RUN)
    assert (row["report"], row["rows"], row["cache_hit"]) == (_REPORT, 3, True)
    found = _items(client, group_by="report")
    assert list(found) == [_REPORT]
    one = found[_REPORT]
    assert (one["rows"], one["cache_hits"]) == (3, 1)
    assert one["bridge_timing"] == {
        "calls": 1,
        "avg_login_wait_ms": 4.0,
        "avg_getsql_ms": 300.0,
        "avg_read_ms": 20.0,
    }


def test_failed_uap_runs_count_against_the_requested_report(tmp_path: Path) -> None:
    bridge = _Bridge()
    bridge.error = ApiError(504, "report_timeout", "超时")
    client = _open(tmp_path, bridge)
    assert client.post(_RUN, json=_auth(report=_REPORT)).status_code == 504
    reply = client.get(_CANDIDATES, params={"min_daily_calls": 0, "min_p95_ms": 100000})
    assert reply.status_code == 200, reply.text
    body = reply.json()
    assert body["days"] == 30 and body["from"] < body["to"]
    (item,) = body["items"]
    assert (item["report"], item["errors_5xx"], item["reasons"]) == (_REPORT, 1, ["daily_calls"])


@pytest.mark.parametrize(
    ("status", "code"),
    [
        (400, "missing_filter"),
        (403, "forbidden"),
        (404, "report_not_found"),
        (409, "report_not_runnable"),
        (422, "report_not_runnable"),
    ],
)
def test_refused_uap_runs_leave_no_report(tmp_path: Path, capsys, status: int, code: str) -> None:
    bridge = _Bridge()
    bridge.error = ApiError(status, code, "拒绝")
    client = _open(tmp_path, bridge)
    assert client.post(_RUN, json=_auth(report=_REPORT)).status_code == status
    assert "report" not in _failed_line(capsys.readouterr().out, _RUN)
    assert _items(client, group_by="report") == {}
    assert _items(client)["co:reports/uap/run"]["errors_4xx"] == 1


def test_uap_runs_refused_before_the_bridge_leave_no_report(tmp_path: Path, capsys) -> None:
    client = _open(tmp_path)
    assert client.post(_RUN, json=_auth(acc="001", report=_REPORT)).status_code == 403
    assert client.app.state.co_bridge.calls == []
    assert "report" not in _failed_line(capsys.readouterr().out, _RUN)
    assert _items(client, group_by="report") == {}


@pytest.mark.parametrize(("status", "code"), [(429, "rate_limited"), (502, "report_failed"), (503, "u8_license_full")])
def test_retryable_and_server_failures_keep_a_guid_report(tmp_path: Path, capsys, status: int, code: str) -> None:
    bridge = _Bridge()
    bridge.error = ApiError(status, code, "失败")
    client = _open(tmp_path, bridge)
    assert client.post(_RUN, json=_auth(report=_GUID)).status_code == status
    assert _failed_line(capsys.readouterr().out, _RUN)["report"] == _GUID
    assert list(_items(client, group_by="report")) == [_GUID]


def test_candidates_use_the_default_thresholds(tmp_path: Path) -> None:
    client = _open(tmp_path)
    recorder = client.app.state.stats
    recorder.record(Sample("co:reports/uap/run", 200, 4000, report="IA[__]慢"))
    recorder.record(Sample("co:reports/uap/run", 200, 50, report="IA[__]快"))
    body = client.get(_CANDIDATES).json()
    assert (body["min_daily_calls"], body["min_p95_ms"]) == (20, 2000)
    assert [(item["report"], item["p95_ms"]) for item in body["items"]] == [("IA[__]慢", 5000)]


def test_report_audit_lines_carry_rows_only_when_known(tmp_path: Path, capsys) -> None:
    client = _open(tmp_path)
    client.post(_GL, json=_gl())
    client.post("/v1/co/login-check", json=_auth())
    out = capsys.readouterr().out
    gl = audit_line(out, _GL)
    assert gl["rows"] == 2 and "report" not in gl and "cache_hit" not in gl
    login = audit_line(out, "/v1/co/login-check")
    assert not {"report", "rows", "cache_hit"} & set(login)


def test_no_request_values_reach_the_database(tmp_path: Path) -> None:
    client = _open(tmp_path)
    body = _gl(code_prefix="801999")
    assert client.post(_GL, json=body).status_code == 200
    client.app.state.stats.flush()
    with closing(sqlite3.connect(tmp_path / "stats.db")) as conn:
        rows = conn.execute("SELECT hour_utc, endpoint, report, caller, account FROM usage_hourly").fetchall()
    assert [row[1:] for row in rows] == [("co:reports/gl_balance", "", "tool/tool-a", "803")]
    stored = (tmp_path / "stats.db").read_bytes()
    for value in ("801999", body["password"], body["operator"]):
        assert value.encode("utf-8") not in stored


def test_refused_calls_are_counted(tmp_path: Path) -> None:
    client = _open(tmp_path)
    assert client.post(_GL, json=_gl(acc="001")).status_code == 403
    assert client.post(_GL, json={}).status_code == 400
    one = _items(client, endpoint="co:reports/gl_balance")["co:reports/gl_balance"]
    assert (one["count"], one["errors_4xx"]) == (2, 2)


@pytest.mark.parametrize("path", [_USAGE, _CANDIDATES])
def test_stats_need_the_trust_flag(tmp_path: Path, path: str) -> None:
    config = StatsConfig(db=str(tmp_path / "stats.db"))
    # 没有 stats 的信任项：写权限、经营管理权限、令牌里自带的声明都不行。
    claims = base_claims(u8co_write=True, u8co_read=True, stats=True)
    denied = _client(claims=claims, stats=config).get(path)
    assert denied.status_code == 403 and denied.json()["error"]["code"] == "forbidden"
    flagged = (entry(stats=True),)
    bare = _client(claims=base_claims(), trust=flagged, stats=config).get(path)
    assert bare.status_code == 403
    for claim in ({"u8co_read": True}, {"u8co_write": True}):
        ok = _client(claims=base_claims(**claim), trust=flagged, stats=config).get(path)
        assert ok.status_code == 200, ok.text
    assert _client(auth=False, trust=flagged, stats=config).get(path).status_code == 401


def test_stats_work_without_a_bridge(tmp_path: Path) -> None:
    claims = base_claims(u8co_read=True)
    config = StatsConfig(db=str(tmp_path / "stats.db"))
    client = make_client(claims=claims, trust=(entry(stats=True),), stats=config)
    assert client.get(_USAGE).status_code == 200


def test_stats_reject_bad_queries(tmp_path: Path) -> None:
    client = _open(tmp_path)
    for params in ({"group_by": "operator"}, {"from": "2026-13-01"}, {"unknown": "1"}):
        assert client.get(_USAGE, params=params).status_code == 400, params
    assert client.get(_CANDIDATES, params={"days": 0}).status_code == 400
    ok = client.get(_USAGE, params={"from": "2026-09-01", "to": "2026-09-02"}).json()
    assert (ok["from"], ok["to"]) == ("2026-09-01T00", "2026-09-02T23")


def test_disabled_stats_answer_404_and_say_so_in_health() -> None:
    client = _client(trust=(entry(stats=True),), stats=StatsConfig())
    denied = client.get(_USAGE)
    assert denied.status_code == 404 and denied.json()["error"]["code"] == "stats_not_configured"
    assert client.get("/v1/co/health").json()["stats"] == {"state": "disabled", "pending_keys": 0, "dropped": 0}
    assert "stats" not in client.get("/healthz").json()


def test_unwritable_database_keeps_requests_working(tmp_path: Path) -> None:
    blocker = tmp_path / "data"
    blocker.write_text("", encoding="utf-8")
    client = _open(tmp_path, db=blocker / "stats.db")
    assert client.post(_GL, json=_gl()).status_code == 200
    assert client.app.state.stats.flush() is False
    assert client.post(_GL, json=_gl()).status_code == 200
    health = client.get("/v1/co/health").json()["stats"]
    assert health["state"] == "degraded" and health["pending_keys"] >= 1
    assert str(tmp_path) not in health["last_error"]
    assert client.get("/healthz").json()["stats"] == "degraded"
    failed = client.get(_USAGE)
    assert failed.status_code == 503 and failed.json()["error"]["code"] == "unavailable"


def test_history_stays_readable_when_writes_fail(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    client = _open(tmp_path)
    assert client.post(_GL, json=_gl()).status_code == 200
    assert client.app.state.stats.flush() is True

    def fail(_batch) -> None:
        raise sqlite3.OperationalError("attempt to write a readonly database")

    monkeypatch.setattr(client.app.state.stats.store, "write", fail)
    reply = client.get(_USAGE, params={"endpoint": "co:reports/gl_balance"})
    assert reply.status_code == 200, reply.text
    body = reply.json()
    assert body["total"]["count"] == 1 and body["writer"]["state"] == "degraded"


def test_a_broken_recorder_never_fails_a_request(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    client = _open(tmp_path)

    def broken(_sample) -> None:
        raise RuntimeError("boom")

    monkeypatch.setattr(client.app.state.stats, "record", broken)
    assert client.post(_GL, json=_gl()).status_code == 200


def test_shutdown_flushes_pending_counts(tmp_path: Path) -> None:
    path = tmp_path / "stats.db"
    with make_client(stats=StatsConfig(db=str(path))) as client:
        client.get("/v1/co/meta")
    with closing(sqlite3.connect(path)) as conn:
        assert conn.execute("SELECT endpoint, count FROM usage_hourly").fetchall() == [("co:meta", 1)]


def test_openapi_lists_the_stats_routes() -> None:
    spec = make_client().get("/v1/openapi.json").json()
    for path in (_USAGE, _CANDIDATES):
        operation = spec["paths"][path]["get"]
        assert operation["x-u8co-access"] == "stats"
        assert "权限：调用统计" in operation["description"]
    names = {item["name"] for item in spec["paths"][_USAGE]["get"]["parameters"]}
    assert names == {"from", "to", "group_by", "endpoint", "report"}


def _failed_line(out: str, endpoint: str) -> dict:
    # 失败请求的审计行（tests.support.audit_line 只找 200 的行）。
    for line in out.splitlines():
        if line.startswith("{"):
            payload = json.loads(line)
            if payload.get("endpoint") == endpoint and payload.get("status") != 200:
                return payload
    raise AssertionError("missing audit line")
