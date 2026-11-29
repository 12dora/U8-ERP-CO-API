"""存货核算暂估成本录入 /v1/co/ia/estimate_cost：请求校验、转发的字段、响应放行（含 null）、审计、写入分类和 OpenAPI。桥是本地假桥。"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, WRITE
from u8co_api.errors import ApiError
from u8co_api.write_class import RULES

_PATH = "/v1/co/ia/estimate_cost"
_LINES = [{"inbound_line": 9, "unit_cost": "7.89825"}, {"inbound_line": 3, "unit_cost": 2, "amount": 10.5}]


class _IaBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        if payload.get("dry_run") is True:
            head = {"ok": True, "dry_run": True, "mode": "rollback", "action": "ia_estimate_cost", "docs": []}
            return dict(head, detail={"lines": [{"inbound_line": 9}]})
        lines = [
            {
                "inbound_line": row["inbound_line"],
                "code": "0000000001",
                "unit_cost": 7.89825,
                "amount": 631.86,
                "previous": {"unit_cost": None, "amount": None},
                "bridge_extra": "kept",
            }
            for row in payload["lines"]
        ]
        return {"ok": True, "lines": lines}


def _post(fake: FakeBridge, **extra):
    return _client(fake).post(_PATH, json=_auth(**{"lines": _LINES, **extra}))


def test_forwards_lines_and_keeps_null_previous() -> None:
    fake = _IaBridge()
    ok = _post(fake, expect=[{"inbound_line": 3}, {"inbound_line": 9, "unit_cost": "1.5", "amount": 12}])
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == "/v1/ia/estimate_cost"
    assert sent["lines"] == _LINES
    assert sent["expect"] == [{"inbound_line": 3}, {"inbound_line": 9, "unit_cost": "1.5", "amount": 12}]
    one = ok.json()["lines"][0]
    assert one["inbound_line"] == 9 and one["unit_cost"] == 7.89825 and one["bridge_extra"] == "kept"
    assert one["previous"] == {"unit_cost": None, "amount": None}


def test_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_PATH, json=_auth(lines=_LINES))
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co/v1/ia/estimate_cost")
    assert set(sent) == _sealed("lines", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_ONE = {"inbound_line": 1, "unit_cost": 1}
_REJECTS = (
    {},
    {"lines": []},
    {"lines": [{**_ONE, "inbound_line": i} for i in range(1, 202)]},
    {"lines": [{"inbound_line": 0, "unit_cost": 1}]},
    {"lines": [{"inbound_line": "5", "unit_cost": 1}]},
    {"lines": [{"inbound_line": 1}]},
    {"lines": [{"inbound_line": 1, "unit_cost": -1}]},
    {"lines": [{"inbound_line": 1, "unit_cost": "1e3"}]},
    {"lines": [{"inbound_line": 1, "unit_cost": "1.12345678901"}]},
    {"lines": [{"inbound_line": 1, "unit_cost": True}]},
    {"lines": [{"inbound_line": 1, "unit_cost": 1, "amount": "1.00001"}]},
    {"lines": [{"inbound_line": 1, "unit_cost": 1, "amount": -2}]},
    {"lines": [{**_ONE, "x": 1}]},
    {"lines": [_ONE, _ONE]},
    {"lines": [_ONE], "expect": [{"inbound_line": 2}]},
    {"lines": [_ONE], "expect": [{"inbound_line": 1}, {"inbound_line": 1}]},
    {"lines": [_ONE], "expect": [{"inbound_line": 1, "unit_cost": -1}]},
    {"lines": [_ONE], "unknown": 1},
)


@pytest.mark.parametrize("body", _REJECTS)
def test_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_auth(**body))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


@pytest.mark.parametrize("cost", (0, 1, 7.5, "0", "12.0000000001", 1e-05, "123456789012"))
def test_cost_shapes_accepted(cost) -> None:
    fake = _IaBridge()
    ok = _post(fake, lines=[{"inbound_line": 1, "unit_cost": cost}])
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["lines"][0]["unit_cost"] == cost


def test_dry_run_returns_the_preview() -> None:
    fake = _IaBridge()
    ok = _post(fake, dry_run=True)
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    body = ok.json()
    assert body["mode"] == "rollback"
    assert body["detail"]["lines"][0]["inbound_line"] == 9


def test_audit_names_the_line_count(capsys) -> None:
    ok = _post(_IaBridge())
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert audit_line(out, _PATH)["action"].endswith("#lines:2")


@pytest.mark.parametrize(
    ("status", "code"),
    (
        (404, "not_found"),
        (409, "period_closed"),
        (409, "state_mismatch"),
        (409, "u8_rejected"),
        (403, "no_permission"),
        (403, "test_account_only"),
        (403, "feature_disabled"),
        (403, "account_read_only"),
        (504, "outcome_unknown"),
    ),
)
def test_bridge_errors_pass_through(status: int, code: str) -> None:
    fake = _IaBridge()
    fake.error = ApiError(status, code, "该入库单不支持接口录入暂估成本")
    denied = _post(fake)
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_write_class_and_access() -> None:
    assert RULES["ia/estimate_cost"] == ("ia", "estimate_cost")
    assert ACCESS["co:ia/estimate_cost"] == WRITE


def test_in_openapi_as_write() -> None:
    op = _spec()["paths"][_PATH]["post"]
    assert op["summary"] == "录入暂估成本"
    assert op["operationId"] == "coIaEstimateCost"
    assert op["tags"] == ["存货核算"]
    assert "权限：写" in op["description"]
    assert "IA0020" in op["description"]
    assert "Pu_WBRkdCostPrice" in op["description"]
