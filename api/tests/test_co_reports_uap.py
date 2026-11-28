"""通用报表 /v1/co/reports/uap/catalog、describe、run：请求形状、转发、只读权限、错误映射和 Retry-After、
调用统计字段、读取超时、OpenAPI。假桥在本机。"""

from __future__ import annotations

import contextlib
import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest
from pydantic import ValidationError
from tests.support import audit_line, base_claims, write_keys
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _HEX, _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api import co_call
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_client import UAP_RUN_TIMEOUT, CoBridge
from u8co_api.co_models_reports_uap import ReportUapCatalogIn, ReportUapRunIn
from u8co_api.errors import ApiError

_CATALOG = "/v1/co/reports/uap/catalog"
_DESCRIBE = "/v1/co/reports/uap/describe"
_RUN = "/v1/co/reports/uap/run"
_LOGIN = {"acc": "801", "operator": "op001", "password": "x"}
_REPORT = "SA[__]示例报表"
_FILTERS = {
    "dDate": ["2026-08-01", "2026-08-31"],
    "state": ["甲", "乙", "丙"],
    "one": ["甲"],
    "cCusCode": "C900001",
    "empty": "",
    "count": 3,
    "rate": 1.5,
    "flag": True,
    "between": [1, 9.5],
    "A.cInvCode": "9909001",
}


def _run(**extra) -> ReportUapRunIn:
    return ReportUapRunIn(**_LOGIN, report=_REPORT, **extra)


def test_run_model_keeps_filter_values_and_types() -> None:
    dumped = _run(filters=_FILTERS, view="v1", after="abc", limit=1000).model_dump(exclude_none=True)
    assert dumped["filters"] == _FILTERS
    assert type(dumped["filters"]["count"]) is int
    assert type(dumped["filters"]["rate"]) is float
    assert dumped["filters"]["flag"] is True


def test_run_model_defaults_are_left_to_the_bridge() -> None:
    model = _run()
    assert (model.view, model.filters, model.after, model.limit) == (None, None, None, None)
    assert model.audit_ref() == _REPORT


@pytest.mark.parametrize(
    "filters",
    (
        {"a": None},
        {"a": {}},
        {"a": []},
        {"a": [True, False]},
        {"a": [1, 2, 3]},
        {"a": [["x"], "y"]},
        {"a": [None, "x"]},
        {"a": float("nan")},
        {"a": "x" * 1001},
        {"a": ["x"] * 201},
        {"": "x"},
        {" ": "x"},
        {"a\n": "x"},
        {"k" * 101: "x"},
        {f"k{index}": 1 for index in range(101)},
        [],
        "dDate=1",
    ),
)
def test_run_model_rejects_bad_filters(filters: object) -> None:
    with pytest.raises(ValidationError):
        _run(filters=filters)


@pytest.mark.parametrize(
    "extra",
    (
        {"limit": 0},
        {"limit": 1001},
        {"limit": "10"},
        {"after": ""},
        {"view": " "},
        {"debug": True},
        {"report": ""},
        {"report": "x" * 101},
        {"report": "a\tb"},
    ),
)
def test_run_model_rejects_bad_fields(extra: dict) -> None:
    with pytest.raises(ValidationError):
        ReportUapRunIn(**{**_LOGIN, "report": _REPORT, **extra})


def test_run_model_requires_a_report() -> None:
    with pytest.raises(ValidationError):
        ReportUapRunIn(**_LOGIN)


def test_catalog_model_bounds() -> None:
    assert ReportUapCatalogIn(**_LOGIN, sub="SA", q="明细", limit=500).limit == 500
    for extra in ({"limit": 0}, {"limit": 501}, {"sub": "S A"}, {"q": " "}, {"report": _REPORT}):
        with pytest.raises(ValidationError):
            ReportUapCatalogIn(**_LOGIN, **extra)


@pytest.mark.parametrize(
    ("path", "body", "keys"),
    (
        (_CATALOG, {}, ()),
        (_CATALOG, {"sub": "SA", "q": "明细", "after": "c1", "limit": 5}, ("sub", "q", "after", "limit")),
        (_DESCRIBE, {"report": _REPORT}, ("report",)),
        (_DESCRIBE, {"report": "SA0001", "view": "v1"}, ("report", "view")),
        (_RUN, {"report": _REPORT}, ("report",)),
        (
            _RUN,
            {"report": _REPORT, "view": "v1", "filters": _FILTERS, "after": "c1", "limit": 5},
            ("report", "view", "filters", "after", "limit"),
        ),
    ),
)
def test_routes_forward_exact_sealed_keys(path: str, body: dict, keys: tuple) -> None:
    with _Up() as server:
        response = _wired(server.base_url).post(path, json=_auth(**body))
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
    sent = json.loads(raw)
    assert method == "POST"
    assert seen == path.replace("/v1/co/", "/u8co/v1/")
    assert set(sent) == write_keys(path, _sealed(*keys))
    assert _SECRET.encode() not in raw
    if "filters" in body:
        assert sent["filters"] == _FILTERS


def test_invalid_filter_is_400_naming_the_item_without_calling() -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_RUN, json=_auth(report=_REPORT, filters={"dDate": []}))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert error["code"] == "bad_request"
    assert error["field"] == "filters"
    assert "dDate" in error["message"]
    assert fake.calls == []


@pytest.mark.parametrize("path", (_CATALOG, _DESCRIBE, _RUN))
def test_routes_are_read_only_and_gated(path: str) -> None:
    assert ACCESS["co:" + path.removeprefix("/v1/co/")] == READ
    body = _auth() if path == _CATALOG else _auth(report=_REPORT)
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(path, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(path, json=body).status_code == 403
    outside = _client(fake).post(path, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True), read_only_accounts=("803",)).post(path, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == path.replace("/v1/co/", "/v1/")


class _Replying(FakeBridge):
    def __init__(self, reply: dict) -> None:
        super().__init__()
        self.reply = reply

    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        return json.loads(json.dumps(self.reply))


_RUN_REPLY = {
    "ok": True,
    "report": {"id": _REPORT, "menu": "SA0001", "sub": "SA", "name": "示例报表"},
    "view": "v1",
    "columns": [{"name": "发货数量", "type": "number"}, {"name": "cDefine1", "type": "string", "caption": None}],
    "rows": [[1.5, None], [None, "示例"]],
    "total": 2,
    "next": None,
    "cache_hit": True,
    "expires_at": "2026-09-27T00:10:00",
    "timing": {"login_wait_ms": 3, "getsql_ms": 400, "read_ms": 12},
    "extra": 1,
}


def test_run_response_is_what_the_bridge_sent() -> None:
    response = _client(_Replying(_RUN_REPLY)).post(_RUN, json=_auth(report="SA0001"))
    assert response.status_code == 200, response.text
    assert response.json() == _RUN_REPLY


def test_catalog_and_describe_keep_null_values() -> None:
    item = {"id": _REPORT, "menu": "SA0001", "runnable": True, "function_id": None}
    catalog = {"ok": True, "items": [item], "next": None}
    assert _client(_Replying(catalog)).post(_CATALOG, json=_auth()).json() == catalog
    entry = {"name": "dDate", "type": "date", "range": True, "default": None, "options": None}
    described = {"ok": True, "report": item, "filters": [entry], "views": [], "columns": []}
    assert _client(_Replying(described)).post(_DESCRIBE, json=_auth(report=_REPORT)).json() == described


def _seen_states(monkeypatch: pytest.MonkeyPatch, name: str) -> list:
    """记下 call_route 的统计钩子处理过的 request.state。"""
    seen: list = []
    real = getattr(co_call, name)

    def spy(request, *args, **kwargs):
        real(request, *args, **kwargs)
        seen.append(request.state)

    monkeypatch.setattr(co_call, name, spy)
    return seen


def test_run_sets_the_stats_fields(monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture) -> None:
    seen = _seen_states(monkeypatch, "note_reply")
    body = _auth(report="SA0001", filters={"dDate": ["2026-08-01", "2026-08-31"]})
    response = _client(_Replying(_RUN_REPLY)).post(_RUN, json=body)
    assert response.status_code == 200, response.text
    state = seen[-1]
    assert state.stats_report == _REPORT
    assert state.stats_rows == 2
    assert state.stats_cache_hit is True
    assert state.stats_timing == {"login_wait_ms": 3, "getsql_ms": 400, "read_ms": 12}
    line = audit_line(capsys.readouterr().out, _RUN)
    assert (line["report"], line["rows"], line["cache_hit"]) == (_REPORT, 2, True)
    assert "dDate" not in json.dumps(line)


def test_failed_run_is_still_counted_against_the_report(monkeypatch: pytest.MonkeyPatch) -> None:
    seen = _seen_states(monkeypatch, "note_request")
    fake = FakeBridge()
    fake.error = ApiError(504, "report_timeout", "超时")
    assert _client(fake).post(_RUN, json=_auth(report=_REPORT)).status_code == 504
    assert seen[-1].stats_report == _REPORT


@pytest.mark.parametrize("path", (_CATALOG, _DESCRIBE, _RUN))
def test_no_answer_from_the_bridge_is_retryable_unavailable(path: str) -> None:
    fake = FakeBridge()
    fake.error = ApiError(504, "outcome_unknown", "已送出请求但没有收到结果")
    body = _auth() if path == _CATALOG else _auth(report=_REPORT)
    response = _client(fake).post(path, json=body)
    assert response.status_code == 503, response.text
    error = response.json()["error"]
    assert error["code"] == "unavailable"
    assert error["retryable"] is True
    assert "写入" not in error["hint"]


class _Failing(BaseHTTPRequestHandler):
    def do_POST(self) -> None:
        self.rfile.read(int(self.headers.get("Content-Length", "0")))
        status, body, headers = self.server.reply
        raw = json.dumps(body, ensure_ascii=False).encode()
        self.send_response(status)
        for key, value in headers.items():
            self.send_header(key, value)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def log_message(self, _fmt: str, *_args: object) -> None:
        return None


@contextlib.contextmanager
def _failing(status: int, body: dict, headers: dict):
    server = ThreadingHTTPServer(("127.0.0.1", 0), _Failing)
    server.reply = (status, body, headers)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield _wired(f"http://127.0.0.1:{server.server_address[1]}/u8co")
    finally:
        server.shutdown()
        server.server_close()


@pytest.mark.parametrize(
    ("status", "code"),
    (
        (400, "missing_filter"),
        (400, "bad_filter"),
        (400, "cursor_mismatch"),
        (403, "no_permission"),
        (403, "report_not_verified"),
        (404, "report_not_found"),
        (409, "report_not_runnable"),
        (422, "report_not_runnable"),
        (429, "rate_limited"),
        (502, "report_failed"),
        (503, "u8_license_full"),
        (504, "report_timeout"),
    ),
)
def test_bridge_errors_map_one_to_one(status: int, code: str) -> None:
    with _failing(status, {"ok": False, "code": code, "message": "示例说明"}, {}) as client:
        response = client.post(_RUN, json=_auth(report=_REPORT))
    assert response.status_code == status, response.text
    error = response.json()["error"]
    assert (error["code"], error["message"]) == (code, "示例说明")


def test_missing_filter_keeps_the_item_detail() -> None:
    detail = {"name": "dDate", "caption": "单据日期"}
    body = {"ok": False, "code": "missing_filter", "message": "缺少必填过滤项", "detail": detail}
    with _failing(400, body, {}) as client:
        error = client.post(_RUN, json=_auth(report=_REPORT)).json()["error"]
    assert error["detail"] == detail
    assert "describe" in error["hint"]


@pytest.mark.parametrize(
    ("status", "code", "headers", "detail", "wait"),
    (
        (429, "rate_limited", {"Retry-After": "37"}, None, "37"),
        (503, "u8_license_full", {"Retry-After": "37"}, None, "37"),
        (429, "rate_limited", {}, {"retry_after_seconds": 12}, "12"),
        (429, "rate_limited", {}, None, "10"),
        (429, "rate_limited", {"Retry-After": "soon"}, None, "10"),
        (429, "rate_limited", {"Retry-After": "0"}, {"retry_after_seconds": True}, "10"),
        (503, "u8_license_full", {}, None, "60"),
        (503, "u8_license_full", {}, {"retry_after_seconds": 15}, "15"),
        (504, "report_timeout", {"Retry-After": "37"}, None, None),
    ),
)
def test_retry_after_is_passed_through(status: int, code: str, headers: dict, detail, wait) -> None:
    body = {"ok": False, "code": code, "message": "示例说明"}
    if detail is not None:
        body["detail"] = detail
    with _failing(status, body, headers) as client:
        response = client.post(_RUN, json=_auth(report=_REPORT))
    assert response.status_code == status, response.text
    assert response.headers.get("retry-after") == wait


@pytest.mark.parametrize(("configured", "run"), ((90, UAP_RUN_TIMEOUT), (300, 300)))
def test_run_read_timeout_exceeds_the_bridge_budget(monkeypatch: pytest.MonkeyPatch, configured, run) -> None:
    seen: list[float] = []

    def fake_send(*args, **kwargs):
        seen.append(args[-1])
        return 200, b'{"ok":true}'

    monkeypatch.setattr(CoBridge, "_send", fake_send)
    bridge = CoBridge("http://127.0.0.1:9/u8co", _HEX, timeout=configured)
    login = {"acc": "803", "operator": "op001", "password": "x"}
    for path in ("/v1/reports/uap/run", "/v1/reports/uap/describe", "/v1/reports/uap/catalog"):
        bridge.call(path, dict(login))
    assert seen == [run, configured, configured]
    assert UAP_RUN_TIMEOUT > 60


@pytest.mark.parametrize(
    ("path", "operation_id"),
    ((_CATALOG, "coReportUapCatalog"), (_DESCRIBE, "coReportUapDescribe"), (_RUN, "coReportUapRun")),
)
def test_openapi_entries(path: str, operation_id: str) -> None:
    operation = _spec()["paths"][path]["post"]
    assert operation["operationId"] == operation_id
    assert operation["tags"] == ["报表"]
    assert operation["x-u8co-access"] == "read"
    assert "权限：只读" in operation["description"]


def test_openapi_run_request_names_filters_and_limit() -> None:
    props = _spec()["components"]["schemas"]["ReportUapRunIn"]["properties"]
    assert {"report", "view", "filters", "after", "limit"} <= set(props)
    assert "区间" in props["filters"]["description"]
