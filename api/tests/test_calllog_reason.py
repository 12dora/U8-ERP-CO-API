"""审计行 reason：非 2xx 时记调用方收到的错误消息（http.note_reason 统一记），2xx 为 null。假桥，不访问网络。"""

from __future__ import annotations

import json
from types import SimpleNamespace

from fastapi.testclient import TestClient
from tests.test_co_gate import _SECRET, FakeBridge, _client, _login
from tests.test_write_policy import _CREATE, _OPEN, _sale_order, _setup
from u8co_api.co_bridge import to_api_error
from u8co_api.errors import ApiError
from u8co_api.http import note_reason

_PATH = "/v1/co/login-check"
_BODY = _login(type="sale_order", head={"a": "b"}, lines=[{"a": 1}])


def _line(out: str, endpoint: str, status: int) -> dict:
    lines = [json.loads(line) for line in out.splitlines() if line.startswith("{")]
    found = [item for item in lines if item.get("endpoint") == endpoint and item.get("status") == status]
    assert found, "missing audit line"
    return found[-1]


def test_reason_is_null_on_success(capsys) -> None:
    client = _client()
    assert client.post(_PATH, json=_login()).status_code == 200
    line = _line(capsys.readouterr().out, _PATH, 200)
    assert line["reason"] is None


def test_bridge_refusal_reason_is_the_message_the_caller_got(capsys) -> None:
    fake = FakeBridge()
    fake.error = to_api_error(409, {"ok": False, "code": "u8_rejected", "message": "期间已结账\n请先反结账"})
    client = _client(fake)
    capsys.readouterr()
    response = client.post(_CREATE, json=_BODY)
    assert response.status_code == 409
    line = _line(capsys.readouterr().out, _CREATE, 409)
    assert line["outcome"] == "u8_rejected"
    assert line["reason"] == response.json()["error"]["message"]
    assert "期间已结账" in line["reason"] and "\n" not in line["reason"]


def test_policy_refusal_reason(tmp_path, capsys) -> None:
    client, fake, _ = _setup(tmp_path, {**_OPEN, "freeze": {"global": True}})
    capsys.readouterr()
    response = client.post(_CREATE, json=_sale_order())
    assert response.status_code == 503
    line = _line(capsys.readouterr().out, _CREATE, 503)
    assert line["outcome"] == "write_frozen"
    assert line["reason"] == response.json()["error"]["message"] != ""
    assert fake.calls == []


def test_read_only_refusal_reason(capsys) -> None:
    client = _client(FakeBridge(), read_only_accounts=("803",))
    response = client.post(_CREATE, json=_BODY)
    assert response.status_code == 403
    line = _line(capsys.readouterr().out, _CREATE, 403)
    assert line["outcome"] == "account_read_only"
    assert line["reason"] == "该账套只开放读取"


def test_validation_reason_names_the_field_but_not_the_values(capsys) -> None:
    client = _client()
    response = client.post(_PATH, json={"acc": "803", "operator": "op001", "password": _SECRET, "year": ["x"]})
    assert response.status_code == 400
    out = capsys.readouterr().out
    line = _line(out, _PATH, 400)
    assert line["reason"] == response.json()["error"]["message"]
    assert line["reason"].startswith("请求参数无效")
    assert _SECRET not in out


def test_bridge_422_reason(capsys) -> None:
    fake = FakeBridge()
    fake.error = ApiError(422, "login_failed", "登录失败：口令不对")
    client = _client(fake)
    response = client.post(_PATH, json=_login())
    assert response.status_code == 422
    line = _line(capsys.readouterr().out, _PATH, 422)
    assert (line["outcome"], line["reason"]) == ("login_failed", "登录失败：口令不对")


def test_auth_failure_reason_has_no_token(capsys) -> None:
    client = _client()
    token = "tok-" + "z" * 40
    client.headers["Authorization"] = f"Bearer {token}"
    response = client.post(_PATH, json=_login())
    assert response.status_code == 401
    out = capsys.readouterr().out
    line = _line(out, _PATH, 401)
    assert line["reason"] == response.json()["error"]["message"]
    assert token not in out and _SECRET not in out


def test_missing_token_and_unknown_path_have_reasons(capsys) -> None:
    anonymous = _client(auth=False)
    assert anonymous.post(_PATH, json=_login()).status_code == 401
    assert _line(capsys.readouterr().out, _PATH, 401)["reason"]
    client = _client()
    assert client.get("/v1/co/no-such-route").status_code == 404
    assert _line(capsys.readouterr().out, "/v1/co/no-such-route", 404)["reason"] == "路径不存在"


def test_long_message_is_truncated_to_500_characters(capsys) -> None:
    fake = FakeBridge()
    fake.error = ApiError(409, "conflict", "拒" * 800)
    client = _client(fake)
    assert client.post(_PATH, json=_login()).status_code == 409
    reason = _line(capsys.readouterr().out, _PATH, 409)["reason"]
    assert len(reason) == 500 and reason.endswith("…")


def test_note_reason_strips_control_characters_and_keeps_short_text() -> None:
    request = SimpleNamespace(state=SimpleNamespace())
    note_reason(request, "第一行\r\n第二行\t结尾 ")
    assert request.state.audit_reason == "第一行 第二行 结尾"
    note_reason(request, "a" * 500)
    assert request.state.audit_reason == "a" * 500
    note_reason(request, "a" * 501)
    assert len(request.state.audit_reason) == 500


def test_an_unexpected_exception_is_logged_with_the_code_the_caller_got(monkeypatch, capsys) -> None:
    fake = FakeBridge()
    fake.error = RuntimeError("boom")  # type: ignore[assignment]
    client = TestClient(_client(fake).app, raise_server_exceptions=False, headers=_client(fake).headers)
    response = client.post(_PATH, json=_login())
    assert response.status_code == 500
    line = _line(capsys.readouterr().out, _PATH, 500)
    assert (line["code"], line["reason"]) == (response.json()["error"]["code"], response.json()["error"]["message"])
