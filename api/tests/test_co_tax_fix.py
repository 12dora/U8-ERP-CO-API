"""销售发票行税额拆分修正 /v1/co/vouchers/tax_fix：请求校验、转发给桥的字段、响应放行、审计和 OpenAPI。
假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.errors import ApiError

_PATH = "/v1/co/vouchers/tax_fix"
_BRIDGE = "/v1/vouchers/tax_fix"
_LINES = [
    {"id": 900000011, "imoney": 1000.01, "expect": {"imoney": 1000.00}},
    {"id": 900000012, "imoney": 100, "expect": {"imoney": 100}},
]
_FOUR = {"imoney": 1000.00, "itax": 130.00, "inatmoney": 1000.00, "inattax": 130.00}


class _FixBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        lines = [{"id": line["id"], "changed": True, "before": dict(_FOUR), "after": dict(_FOUR)} for line in payload["lines"]]
        if payload.get("dry_run") is True:
            return {
                "ok": True, "dry_run": True, "mode": "validate", "type": "sale_invoice", "id": payload["id"],
                "detail": {"changed": True, "lines": lines},
            }
        return {"ok": True, "type": "sale_invoice", "id": payload["id"], "code": "INV0001", "changed": True, "lines": lines}


def _body(**over) -> dict:
    body = _auth(type="sale_invoice", id=1000000001, lines=json.loads(json.dumps(_LINES)))
    body.update(over)
    return body


def _line(**over) -> dict:
    line = {"id": 5, "imoney": 1.01, "expect": {"imoney": 1}}
    line.update(over)
    return line


def test_tax_fix_forwards_and_returns_lines() -> None:
    fake = _FixBridge()
    ok = _client(fake).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == _BRIDGE
    assert (sent["type"], sent["id"]) == ("sale_invoice", 1000000001)
    assert sent["lines"] == _LINES
    body = ok.json()
    assert (body["ok"], body["changed"], body["code"]) == (True, True, "INV0001")
    assert [line["id"] for line in body["lines"]] == [900000011, 900000012]
    assert body["lines"][0]["after"] == _FOUR


def test_negative_and_zero_amounts_are_forwarded() -> None:
    fake = _FixBridge()
    lines = [_line(imoney=-10.01, expect={"imoney": -10}), _line(id=6, imoney=0, expect={"imoney": 0.5})]
    assert _client(fake).post(_PATH, json=_body(lines=lines)).status_code == 200
    assert fake.calls[-1][1]["lines"] == lines


def test_two_hundred_lines_are_allowed() -> None:
    fake = _FixBridge()
    lines = [_line(id=index + 1) for index in range(200)]
    assert _client(fake).post(_PATH, json=_body(lines=lines)).status_code == 200


def test_sealed_keys() -> None:
    with _Up() as server:
        _wired(server.base_url).post(_PATH, json=_body())
        method, seen, raw = server.httpd.hits[-1]
    assert (method, seen) == ("POST", "/u8co" + _BRIDGE)
    assert set(json.loads(raw)) == _sealed("type", "id", "lines", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_REJECTS = (
    _body(type="dispatch"),
    _body(type="purchase_invoice"),
    _body(type=None),
    _body(id=0),
    _body(id=2147483648),
    _body(lines=[]),
    _body(lines=None),
    _body(lines={"id": 5}),
    _body(lines=[_line(id=index + 1) for index in range(201)]),
    _body(lines=[_line(), _line()]),
    _body(lines=[_line(id=0)]),
    _body(lines=[_line(id="5")]),
    _body(lines=[_line(id=True)]),
    _body(lines=[_line(id=2147483648)]),
    _body(lines=[_line(imoney=1.005)]),
    _body(lines=[_line(imoney="1.01")]),
    _body(lines=[_line(imoney=True)]),
    _body(lines=[_line(imoney=None)]),
    _body(lines=[_line(imoney=1000000000000.01)]),
    _body(lines=[_line(expect={"imoney": 1.001})]),
    _body(lines=[_line(expect={})]),
    _body(lines=[_line(expect={"imoney": 1, "itax": 0})]),
    _body(lines=[_line(expect=1)]),
    _body(lines=[_line(itax=0.12)]),
    _body(lines=[{"id": 5, "imoney": 1}]),
    _body(head={"cMemo": "x"}),
    _body(fields={"imoney": 1}),
    _auth(type="sale_invoice", lines=list(_LINES)),
    _auth(type="sale_invoice", id=1),
)


@pytest.mark.parametrize("body", _REJECTS)
def test_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_non_finite_amount_is_refused() -> None:
    fake = FakeBridge()
    raw = json.dumps(_body(lines=[_line()])).replace('"imoney": 1.01', '"imoney": NaN')
    denied = _client(fake).post(_PATH, content=raw, headers={"content-type": "application/json"})
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


def test_audit_names_the_invoice(capsys) -> None:
    ok = _client(_FixBridge()).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    line = audit_line(out, _PATH)
    assert line["action"].endswith("#1000000001")
    assert (line["type"], line["op"]) == ("sale_invoice", "tax_fix")


@pytest.mark.parametrize(
    ("status", "code"),
    (
        (400, "bad_request"),
        (404, "not_found"),
        (409, "state_mismatch"),
        (409, "expect_mismatch"),
        (504, "outcome_unknown"),
    ),
)
def test_bridge_errors_pass_through(status: int, code: str) -> None:
    fake = _FixBridge()
    fake.error = ApiError(status, code, "桥的中文说明")
    denied = _client(fake).post(_PATH, json=_body())
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_dry_run_is_forwarded_as_validate() -> None:
    fake = _FixBridge()
    ok = _client(fake).post(_PATH, json=_body(dry_run=True))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    data = ok.json()
    assert (data["dry_run"], data["mode"]) == (True, "validate")
    assert data["detail"]["lines"][0]["id"] == 900000011


def test_dry_run_refuses_idempotency_key() -> None:
    fake = _FixBridge()
    denied = _client(fake).post(_PATH, json=_body(dry_run=True), headers={"Idempotency-Key": "fix-1"})
    assert denied.status_code == 400
    assert fake.calls == []


def test_openapi_lists_the_write() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == "修正销售发票行税额拆分"
    assert operation["operationId"] == "coVoucherTaxFix"
    description = operation["description"]
    assert "权限：写" in description
    for word in ("imoney", "expect", "iNatMoney", "state_mismatch", "expect_mismatch", "outcome_unknown", "SA03030202",
                 "SA03030302", "changed=false", "Ar_Detail"):
        assert word in description
