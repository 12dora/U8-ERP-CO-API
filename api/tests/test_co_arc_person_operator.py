"""人员对应操作员 /v1/co/archives/person_operator：请求校验、转发给桥的字段、响应放行、审计和 OpenAPI。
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

_PATH = "/v1/co/archives/person_operator"
_BRIDGE = "/v1/archives/person_operator"
_PERSON = "P900011"
_USER = "op002"


class _OperatorBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        body = {"ok": True, "person": payload["person"], "user": payload["user"]}
        linked = payload["action"] == "link"
        if payload.get("dry_run") is True:
            return {**body, "dry_run": True, "mode": "rollback", "linked": linked}
        return {**body, "linked": linked}


def _body(**over) -> dict:
    body = _auth(person=_PERSON, user=_USER, action="link")
    body.update(over)
    return body


def test_forwards_the_three_keys() -> None:
    fake = _OperatorBridge()
    ok = _client(fake).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == _BRIDGE
    assert (sent["person"], sent["user"], sent["action"]) == (_PERSON, _USER, "link")
    assert ok.json() == {"ok": True, "person": _PERSON, "user": _USER, "linked": True}
    off = _client(fake).post(_PATH, json=_body(action="unlink"))
    assert off.status_code == 200, off.text
    assert off.json()["linked"] is False


def test_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_PATH, json=_body())
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co" + _BRIDGE)
    assert set(sent) == _sealed("person", "user", "action", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_REJECTS = (
    _body(action="replace"),
    _body(action="LINK"),
    _body(action=None),
    _auth(person=_PERSON, user=_USER),
    _auth(user=_USER, action="link"),
    _auth(person=_PERSON, action="link"),
    _body(person=""),
    _body(person="P" * 31),
    _body(person=" P900011"),
    _body(person=None),
    _body(user=""),
    _body(user="o" * 21),
    _body(user="op002 "),
    _body(user=None),
    _body(user=1),
    _body(code=_PERSON),
    _body(expect=True),
)


@pytest.mark.parametrize("body", _REJECTS)
def test_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_audit_names_the_person(capsys) -> None:
    ok = _client(_OperatorBridge()).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    line = audit_line(out, _PATH)
    assert line["action"].endswith("#person:P900011")
    assert (line["type"], line["op"]) == ("archives", "person_operator")


@pytest.mark.parametrize(
    ("status", "code"),
    [
        (404, "not_found"),
        (409, "state_mismatch"),
        (504, "outcome_unknown"),
    ],
)
def test_bridge_errors_pass_through(status: int, code: str) -> None:
    fake = _OperatorBridge()
    fake.error = ApiError(status, code, "说明")
    denied = _client(fake).post(_PATH, json=_body())
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_state_mismatch_current_reaches_the_caller() -> None:
    bridge = {"ok": False, "code": "state_mismatch", "message": "已对应", "detail": {"current": {"user": "op003"}}}
    fake = _OperatorBridge()
    fake.error = to_api_error(409, bridge)
    denied = _client(fake).post(_PATH, json=_body())
    assert denied.status_code == 409
    assert denied.json()["error"]["detail"] == {"current": {"user": "op003"}}


def test_dry_run_is_forwarded_as_rollback() -> None:
    fake = _OperatorBridge()
    ok = _client(fake).post(_PATH, json=_body(dry_run=True))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    data = ok.json()
    assert (data["dry_run"], data["mode"], data["person"], data["linked"]) == (True, "rollback", _PERSON, True)


def test_openapi_lists_the_write() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == "建立或解除人员与操作员的对应"
    assert operation["operationId"] == "coArchivePersonOperator"
    assert operation["tags"] == ["基础档案"]
    assert "权限：写" in operation["description"]
    for word in ("AS020R", "person_operator", "state_mismatch", "outcome_unknown"):
        assert word in operation["description"]
