"""凭证整理 /v1/co/gl/vouchers/compact、总账选项修改 /v1/co/gl/options：请求校验、转发给桥的字段、响应放行、
写入分类、审计和 OpenAPI。桥是本地假桥。"""

from __future__ import annotations

import pytest
from tests.support import audit_line
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, WRITE
from u8co_api.errors import ApiError
from u8co_api.write_class import RULES

_COMPACT = "/v1/co/gl/vouchers/compact"
_OPTIONS = "/v1/co/gl/options"


class _NetBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        if path.endswith("/compact"):
            return {
                "ok": True,
                "fiscal_year": 2026,
                "period": payload["period"],
                "order": payload.get("order", "number"),
                "signs": [{"sign": "收", "renumbered": 35, "last_no": 46, "extra": "kept"}],
                "bridge_note": "kept",
            }
        return {"ok": True, "saved": len(payload["items"]), "items": dict(payload["items"]), "bridge_note": "kept"}


def test_compact_forwards_fields_and_keeps_bridge_fields() -> None:
    fake = _NetBridge()
    ok = _client(fake).post(_COMPACT, json=_auth(period=9, order="date"))
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == "/v1/gl/vouchers/compact"
    assert (sent["period"], sent["order"]) == (9, "date")
    body = ok.json()
    assert body["signs"][0]["last_no"] == 46
    assert body["signs"][0]["extra"] == "kept"
    assert body["bridge_note"] == "kept"


def test_compact_defaults_to_number_order() -> None:
    fake = _NetBridge()
    assert _client(fake).post(_COMPACT, json=_auth(period=9)).status_code == 200
    assert fake.calls[-1][1]["order"] == "number"


@pytest.mark.parametrize(
    "body",
    [
        _auth(),
        _auth(period=0),
        _auth(period=13),
        _auth(period="9"),
        _auth(period=9, order="voucher"),
        _auth(period=9, fiscal_year=1899),
        _auth(period=9, sign="收"),
    ],
)
def test_compact_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_COMPACT, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_options_forwards_items_unchanged() -> None:
    fake = _NetBridge()
    items = {"bAllowUnCheckOther": False, "iXchgRateStl": 4, "cSepChar": "-"}
    ok = _client(fake).post(_OPTIONS, json=_auth(items=items))
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == "/v1/gl/options"
    assert sent["items"] == items
    assert ok.json()["saved"] == 3


@pytest.mark.parametrize(
    "items",
    [
        {},
        {"b'x": True},
        {"1abc": True},
        {"bCashCode": None},
        {"bCashCode": 1.5},
        {"bCashCode": [True]},
        {"bCashCode": True, "BCASHCODE": False},
        {f"b{i}": True for i in range(31)},
    ],
)
def test_options_invalid_items_do_not_call(items: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_OPTIONS, json=_auth(items=items))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


@pytest.mark.parametrize(
    ("path", "body"),
    [(_COMPACT, {"period": 9}), (_OPTIONS, {"items": {"bCashCode": True}})],
)
@pytest.mark.parametrize(
    ("status", "code"),
    [
        (403, "test_account_only"),
        (403, "feature_disabled"),
        (409, "state_mismatch"),
        (409, "period_closed"),
        (409, "u8_rejected"),
        (504, "outcome_unknown"),
    ],
)
def test_bridge_errors_pass_through(path: str, body: dict, status: int, code: str) -> None:
    fake = _NetBridge()
    fake.error = ApiError(status, code, "桥拒绝")
    denied = _client(fake).post(path, json=_auth(**body))
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_audit_names_the_month_and_the_options(capsys) -> None:
    client = _client(_NetBridge())
    assert client.post(_COMPACT, json=_auth(period=9, fiscal_year=2026)).status_code == 200
    assert client.post(_OPTIONS, json=_auth(items={"bCashCode": True, "bAllowSameCheck": False})).status_code == 200
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert audit_line(out, _COMPACT)["action"].endswith("#2026-9-number")
    assert audit_line(out, _OPTIONS)["action"].endswith("#bAllowSameCheck+1")


def test_writes_are_classified_with_their_own_ops() -> None:
    assert RULES["gl/vouchers/compact"] == ("gl", "compact")
    assert RULES["gl/options"] == ("gl", "options")
    assert RULES["gl/vouchers/delete"] == ("gl", "delete")
    assert ACCESS["co:gl/vouchers/compact"] == WRITE and ACCESS["co:gl/options"] == WRITE


@pytest.mark.parametrize(
    ("path", "summary", "operation_id"),
    [(_COMPACT, "凭证整理", "coGlVoucherCompact"), (_OPTIONS, "修改总账选项", "coGlOptions")],
)
def test_routes_are_in_openapi_as_test_only_writes(path: str, summary: str, operation_id: str) -> None:
    operation = _spec()["paths"][path]["post"]
    assert operation["summary"] == summary
    assert operation["operationId"] == operation_id
    assert operation["tags"] == ["总账凭证"]
    assert "权限：写" in operation["description"]
    assert "测试账套" in operation["description"]
