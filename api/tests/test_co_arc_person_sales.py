"""人员设置 / 取消业务员 /v1/co/archives/person_salesperson：请求校验、转发给桥的字段、响应放行、审计和 OpenAPI。
假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_bridge import to_api_error
from u8co_api.errors import ApiError

_PATH = "/v1/co/archives/person_salesperson"
_BRIDGE = "/v1/archives/person_salesperson"
_CODE = "P900011"


class _SalesBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        body = {"ok": True, "archive": "person", "code": payload["code"], "salesperson": payload["salesperson"]}
        if payload.get("dry_run") is True:
            return {**body, "dry_run": True, "mode": "validate", "changed": True}
        return {**body, "changed": True}


def _body(**over) -> dict:
    body = _auth(code=_CODE, salesperson=True)
    body.update(over)
    return body


def test_forwards_only_the_given_keys() -> None:
    fake = _SalesBridge()
    ok = _client(fake).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == _BRIDGE
    assert (sent["code"], sent["salesperson"]) == (_CODE, True)
    assert not {"dept", "valid_date", "expect", "archive"} & set(sent)
    assert ok.json() == {"ok": True, "archive": "person", "code": _CODE, "salesperson": True, "changed": True}


def test_optional_keys_are_forwarded() -> None:
    fake = _SalesBridge()
    ok = _client(fake).post(_PATH, json=_body(dept="D901", valid_date="2026-10-20", expect=False))
    assert ok.status_code == 200, ok.text
    sent = fake.calls[-1][1]
    assert (sent["dept"], sent["valid_date"], sent["expect"]) == ("D901", "2026-10-20", False)
    off = _client(fake).post(_PATH, json=_body(salesperson=False, expect=True))
    assert off.status_code == 200, off.text
    assert fake.calls[-1][1]["salesperson"] is False


def test_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_PATH, json=_body())
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co" + _BRIDGE)
    assert set(sent) == _sealed("code", "salesperson", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_REJECTS = (
    _body(salesperson="true"),
    _body(salesperson=1),
    _body(salesperson=None),
    _auth(code=_CODE),
    _auth(salesperson=True),
    _body(code=""),
    _body(code="P" * 31),
    _body(dept=""),
    _body(dept="D" * 13),
    _body(dept=" D901"),
    _body(dept=None),
    _body(valid_date="2026/10/20"),
    _body(valid_date="2026-02-30"),
    _body(valid_date=None),
    _body(expect="true"),
    _body(expect=None),
    _body(salesperson=False, dept="D901"),
    _body(salesperson=False, valid_date="2026-10-20"),
    _body(archive="person"),
    _body(fields={"bpsnperson": "1"}),
)


@pytest.mark.parametrize("body", _REJECTS)
def test_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_audit_names_the_person(capsys) -> None:
    ok = _client(_SalesBridge()).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    line = audit_line(out, _PATH)
    assert line["action"].endswith("#person:P900011")
    assert (line["type"], line["op"]) == ("archives", "person_salesperson")


@pytest.mark.parametrize(
    ("status", "code"),
    [
        (404, "not_found"),
        (409, "state_mismatch"),
        (409, "dept_required"),
        (409, "dept_invalid"),
        (409, "u8_rejected"),
        (504, "outcome_unknown"),
    ],
)
def test_bridge_errors_pass_through(status: int, code: str) -> None:
    fake = _SalesBridge()
    fake.error = ApiError(status, code, "说明")
    denied = _client(fake).post(_PATH, json=_body())
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_state_mismatch_current_reaches_the_caller() -> None:
    bridge = {"ok": False, "code": "state_mismatch", "message": "与 expect 不符", "detail": {"current": {"salesperson": True}}}
    fake = _SalesBridge()
    fake.error = to_api_error(409, bridge)
    denied = _client(fake).post(_PATH, json=_body(expect=False))
    assert denied.status_code == 409
    assert denied.json()["error"]["detail"] == {"current": {"salesperson": True}}


def test_dry_run_is_forwarded_as_validate() -> None:
    fake = _SalesBridge()
    ok = _client(fake).post(_PATH, json=_body(dry_run=True))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    data = ok.json()
    assert (data["dry_run"], data["mode"], data["code"]) == (True, "validate", _CODE)


def test_openapi_lists_the_write() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == "设置或取消人员的业务员身份"
    assert operation["operationId"] == "coArchivePersonSalesperson"
    assert operation["tags"] == ["基础档案"]
    assert "权限：写" in operation["description"]
    for word in ("AS020T", "person_salesperson", "dept_required", "outcome_unknown"):
        assert word in operation["description"]
