"""汇兑损益结转 /v1/co/gl/transfer/fx：请求校验、转发的字段、响应放行、错误透传、审计、写入分类和 OpenAPI。桥是本地假桥。"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_bridge import to_api_error
from u8co_api.errors import ApiError
from u8co_api.write_class import RULES

_FX = "/v1/co/gl/transfer/fx"
_MONTH = {"fiscal_year": 2026, "period": 9}
_LINE = {"entry": 1, "account": "801", "debit": 0.0031, "credit": 0, "currency": "USD", "fc_amount": 0, "rate": 7.1234}


class _FxBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        if payload.get("dry_run") is True:
            detail = {"transfer": {"kind": "fx", "sign": "转", "no": 198, "lines": [_LINE], "count": 1}}
            return {"ok": True, "dry_run": True, "mode": "validate", "action": "gl_transfer_fx", "docs": [], "detail": detail}
        return {
            "ok": True,
            "kind": "fx",
            "fiscal_year": 2026,
            "period": 9,
            "sign": "转",
            "no": 198,
            "voucher_date": "2026-09-30",
            "lines": [dict(_LINE, bridge_extra="kept")],
            "count": 1,
        }


def test_forwards_exact_fields_and_keeps_bridge_fields() -> None:
    fake = _FxBridge()
    ok = _client(fake).post(_FX, json=_auth(**_MONTH))
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == "/v1/gl/transfer/fx"
    assert (sent["fiscal_year"], sent["period"]) == (2026, 9)
    for absent in ("accounts", "by_person", "sign", "no", "confirm_unposted"):
        assert absent not in sent
    body = ok.json()
    assert (body["kind"], body["no"], body["count"]) == ("fx", 198, 1)
    assert body["lines"][0]["rate"] == 7.1234
    assert body["lines"][0]["bridge_extra"] == "kept"


def test_forwards_options() -> None:
    fake = _FxBridge()
    body = _auth(accounts=["801", "802"], by_person=True, sign="转", no=12, confirm_unposted=True, **_MONTH)
    ok = _client(fake).post(_FX, json=body)
    assert ok.status_code == 200, ok.text
    sent = fake.calls[-1][1]
    assert sent["accounts"] == ["801", "802"]
    assert (sent["by_person"], sent["sign"], sent["no"], sent["confirm_unposted"]) == (True, "转", 12, True)


def test_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_FX, json=_auth(**_MONTH))
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co/v1/gl/transfer/fx")
    assert set(sent) == _sealed("fiscal_year", "period", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_REJECTS = (
    _auth(period=9),
    _auth(fiscal_year=2026),
    _auth(fiscal_year="2026", period=9),
    _auth(fiscal_year=2026, period=13),
    _auth(accounts=[], **_MONTH),
    _auth(accounts="801", **_MONTH),
    _auth(accounts=[801], **_MONTH),
    _auth(by_person="yes", **_MONTH),
    _auth(sign="转账凭证", **_MONTH),
    _auth(no=0, **_MONTH),
    _auth(no="1", **_MONTH),
    _auth(voucher_date="2026-09-30", **_MONTH),
)


@pytest.mark.parametrize("body", _REJECTS)
def test_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_FX, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_dry_run_passes_detail() -> None:
    fake = _FxBridge()
    ok = _client(fake).post(_FX, json=_auth(dry_run=True, **_MONTH))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    body = ok.json()
    assert body["mode"] == "validate"
    assert body["detail"]["transfer"]["lines"][0]["account"] == "801"


def test_audit_names_the_month(capsys) -> None:
    ok = _client(_FxBridge()).post(_FX, json=_auth(**_MONTH))
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert audit_line(out, _FX)["action"].endswith("#2026-9")


@pytest.mark.parametrize(
    ("status", "code"),
    (
        (403, "test_account_only"),
        (403, "no_permission"),
        (409, "period_closed"),
        (409, "state_mismatch"),
        (409, "u8_rejected"),
        (502, "u8_service_error"),
        (504, "outcome_unknown"),
    ),
)
def test_bridge_errors_pass_through(status: int, code: str) -> None:
    fake = _FxBridge()
    fake.error = ApiError(status, code, "汇兑损益结转只对配置为测试账套的账套开放")
    denied = _client(fake).post(_FX, json=_auth(**_MONTH))
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_service_error_maps_to_502() -> None:
    error = to_api_error(502, {"ok": False, "code": "u8_service_error", "message": "无法连接本机 U8 应用服务"})
    assert (error.status, error.code) == (502, "u8_service_error")


def test_write_class_is_gl_voucher() -> None:
    assert RULES["gl/transfer/fx"] == ("gl", "voucher")


def test_in_openapi_as_write() -> None:
    op = _spec()["paths"][_FX]["post"]
    assert op["summary"] == "汇兑损益结转"
    assert op["operationId"] == "coGlTransferFx"
    assert op["tags"] == ["总账凭证"]
    description = op["description"]
    assert "权限：写" in description
    for word in ("test_account_only", "confirm_unposted", "u8_service_error", "no_permission", "arap/exchange_gain"):
        assert word in description
