"""总账复制凭证 /v1/co/gl/vouchers/copy：请求校验、转发给桥的字段、响应放行、审计、写入分类和 OpenAPI。桥是本地假桥。"""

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

_PATH = "/v1/co/gl/vouchers/copy"
_BRIDGE = "/v1/gl/vouchers/copy"
_KEY = {"period": 12, "sign": "转", "no": 9}


class _CopyBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        if payload.get("dry_run") is True:
            return {"ok": True, "dry_run": True, "mode": "validate", "action": "gl_copy", "docs": []}
        copies = payload.get("copies", 1)
        return {
            "ok": True,
            "period": 12,
            "sign": payload.get("sign_to", payload["sign"]),
            "created": [{"no": 20 + index} for index in range(copies)],
            "source": {"period": payload["period"], "sign": payload["sign"], "no": payload["no"]},
            "bridge_note": "kept",
        }


def test_copy_forwards_exact_fields_and_keeps_bridge_fields() -> None:
    fake = _CopyBridge()
    ok = _client(fake).post(_PATH, json=_auth(**_KEY))
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == _BRIDGE
    assert (sent["period"], sent["sign"], sent["no"]) == (12, "转", 9)
    for name in ("voucher_date", "sign_to", "copies"):
        assert name not in sent
    body = ok.json()
    assert body["created"] == [{"no": 20}]
    assert body["source"] == {"period": 12, "sign": "转", "no": 9}
    assert body["bridge_note"] == "kept"


def test_copy_forwards_date_target_sign_and_copies_when_given() -> None:
    fake = _CopyBridge()
    ok = _client(fake).post(_PATH, json=_auth(voucher_date="2026-01-31", sign_to="付", copies=3, **_KEY))
    assert ok.status_code == 200, ok.text
    sent = fake.calls[-1][1]
    assert (sent["voucher_date"], sent["sign_to"], sent["copies"]) == ("2026-01-31", "付", 3)
    assert [row["no"] for row in ok.json()["created"]] == [20, 21, 22]


def test_copy_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_PATH, json=_auth(copies=2, **_KEY))
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co" + _BRIDGE)
    assert set(sent) == _sealed("period", "sign", "no", "copies", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_REJECTS = (
    _auth(period=12, sign="转"),
    _auth(sign="转", no=9),
    _auth(period=13, sign="转", no=9),
    _auth(period=12, sign="转账凭", no=9),
    _auth(copies=0, **_KEY),
    _auth(copies=21, **_KEY),
    _auth(sign_to="转账凭", **_KEY),
    _auth(voucher_date="2026/01/31", **_KEY),
    _auth(lines=[], **_KEY),
    _auth(head={"sign": "转"}, **_KEY),
)


@pytest.mark.parametrize("body", _REJECTS)
def test_copy_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_copy_audit_names_the_source_voucher(capsys) -> None:
    ok = _client(_CopyBridge()).post(_PATH, json=_auth(copies=2, **_KEY))
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert audit_line(out, _PATH)["action"].endswith("#12-转-9x2")


def test_copy_partial_failure_conflict_passes_through_with_created_detail() -> None:
    fake = _CopyBridge()
    detail = {"period": 12, "sign": "转", "created": [{"no": 20}]}
    body = {"ok": False, "code": "state_mismatch", "message": "第 2 份没有生成（制单序时控制）", "detail": detail}
    fake.error = to_api_error(409, body)
    denied = _client(fake).post(_PATH, json=_auth(copies=2, **_KEY))
    assert denied.status_code == 409
    error = denied.json()["error"]
    assert error["code"] == "state_mismatch"
    assert error["detail"] == detail


def test_copy_outcome_unknown_passes_through() -> None:
    fake = _CopyBridge()
    fake.error = ApiError(504, "outcome_unknown", "凭证已保存（2026年12期 转-20），回读失败")
    denied = _client(fake).post(_PATH, json=_auth(**_KEY))
    assert denied.status_code == 504
    assert denied.json()["error"]["code"] == "outcome_unknown"


def test_copy_dry_run_is_forwarded() -> None:
    fake = _CopyBridge()
    ok = _client(fake).post(_PATH, json=_auth(dry_run=True, **_KEY))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    assert ok.json()["mode"] == "validate"


def test_copy_is_its_own_write_op() -> None:
    assert RULES["gl/vouchers/copy"] == ("gl", "copy")
    assert RULES["gl/vouchers/create"] == ("gl", "create")


def test_copy_is_in_openapi_as_write() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == "复制总账凭证"
    assert operation["operationId"] == "coGlVoucherCopy"
    assert operation["tags"] == ["总账凭证"]
    assert "权限：写" in operation["description"]
    assert "voucher_date" in operation["description"]
    assert "copies" in operation["description"]
