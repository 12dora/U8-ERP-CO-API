"""总账现金流量录入 /v1/co/gl/vouchers/cash_flow：请求校验、转发给桥的字段、响应放行、审计、写入分类和 OpenAPI。桥是本地假桥。"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_bridge import to_api_error
from u8co_api.write_class import RULES

_PATH = "/v1/co/gl/vouchers/cash_flow"
_BRIDGE = "/v1/gl/vouchers/cash_flow"
_KEY = {"period": 9, "sign": "付", "no": 12}
_SPLIT = [{"entry": 1, "cash_flow": [{"item": "07", "credit": 600.0}, {"item": "08", "credit": 400.0}]}]


class _CashBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        if payload.get("dry_run") is True:
            return {"ok": True, "dry_run": True, "mode": "rollback", "action": "gl_cash_flow", "docs": []}
        lines = payload["lines"]
        return {
            "ok": True,
            "period": payload["period"],
            "sign": payload["sign"],
            "no": payload["no"],
            "entries": len(lines),
            "rows": sum(len(line["cash_flow"]) for line in lines),
            "bridge_note": "kept",
        }


def test_cash_flow_forwards_lines_and_keeps_bridge_fields() -> None:
    fake = _CashBridge()
    ok = _client(fake).post(_PATH, json=_auth(lines=_SPLIT, **_KEY))
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == _BRIDGE
    assert (sent["period"], sent["sign"], sent["no"]) == (9, "付", 12)
    assert sent["lines"] == [
        {"entry": 1, "cash_flow": [{"item": "07", "credit": 600.0}, {"item": "08", "credit": 400.0}]}
    ]
    body = ok.json()
    assert (body["entries"], body["rows"], body["bridge_note"]) == (1, 2, "kept")


def test_cash_flow_empty_lines_clears_and_is_forwarded() -> None:
    fake = _CashBridge()
    ok = _client(fake).post(_PATH, json=_auth(lines=[], **_KEY))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["lines"] == []
    assert ok.json()["rows"] == 0


def test_cash_flow_red_amount_is_allowed() -> None:
    fake = _CashBridge()
    lines = [{"entry": 2, "cash_flow": [{"item": "07", "credit": -5.5}]}]
    ok = _client(fake).post(_PATH, json=_auth(lines=lines, **_KEY))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["lines"][0]["cash_flow"][0] == {"item": "07", "credit": -5.5}


def test_cash_flow_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_PATH, json=_auth(lines=_SPLIT, **_KEY))
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co" + _BRIDGE)
    assert set(sent) == _sealed("period", "sign", "no", "lines", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_FLOW = {"item": "07", "debit": 1.0}
_REJECTS = (
    _auth(**_KEY),
    _auth(lines=[{"entry": 1, "cash_flow": [_FLOW]}], period=9, sign="付"),
    _auth(lines=[{"entry": 0, "cash_flow": [_FLOW]}], **_KEY),
    _auth(lines=[{"entry": 1, "cash_flow": []}], **_KEY),
    _auth(lines=[{"entry": 1}], **_KEY),
    _auth(lines=[{"entry": 1, "cash_flow": [{"item": "07"}]}], **_KEY),
    _auth(lines=[{"entry": 1, "cash_flow": [{"item": "07", "debit": 1.0, "credit": 1.0}]}], **_KEY),
    _auth(lines=[{"entry": 1, "cash_flow": [{"item": "07", "debit": 0}]}], **_KEY),
    _auth(lines=[{"entry": 1, "cash_flow": [_FLOW]}, {"entry": 1, "cash_flow": [_FLOW]}], **_KEY),
    _auth(lines=[{"entry": 1, "account": "801", "cash_flow": [_FLOW]}], **_KEY),
    _auth(lines=[{"entry": n, "cash_flow": [_FLOW]} for n in range(1, 52)], **_KEY),
    _auth(lines=[], head={"sign": "付"}, **_KEY),
)


@pytest.mark.parametrize("body", _REJECTS)
def test_cash_flow_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_cash_flow_audit_names_the_voucher(capsys) -> None:
    ok = _client(_CashBridge()).post(_PATH, json=_auth(lines=_SPLIT, **_KEY))
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert audit_line(out, _PATH)["action"].endswith("#9-付-12")


@pytest.mark.parametrize(
    ("code", "message"),
    (
        ("u8_rejected", "U8 拒绝保存现金流量：你能录入的现金流量合计金额:流出 1000.00；实际金额：流出 100.00"),
        ("period_closed", "该月份总账已结账，不能修改现金流量"),
        ("state_mismatch", "作废凭证不能录入现金流量"),
    ),
)
def test_cash_flow_conflicts_pass_through(code: str, message: str) -> None:
    fake = _CashBridge()
    fake.error = to_api_error(409, {"ok": False, "code": code, "message": message})
    denied = _client(fake).post(_PATH, json=_auth(lines=_SPLIT, **_KEY))
    assert denied.status_code == 409
    error = denied.json()["error"]
    assert (error["code"], error["message"]) == (code, message)


def test_cash_flow_dry_run_is_forwarded() -> None:
    fake = _CashBridge()
    ok = _client(fake).post(_PATH, json=_auth(dry_run=True, lines=_SPLIT, **_KEY))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    assert ok.json()["mode"] == "rollback"


def test_cash_flow_is_its_own_write_op() -> None:
    assert RULES["gl/vouchers/cash_flow"] == ("gl", "cash_flow")
    assert RULES["gl/vouchers/update"] == ("gl", "update")


def test_cash_flow_is_in_openapi_as_write() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == "录入总账凭证的现金流量"
    assert operation["operationId"] == "coGlVoucherCashFlow"
    assert operation["tags"] == ["总账凭证"]
    assert "权限：写" in operation["description"]
    assert "period_closed" in operation["description"]
