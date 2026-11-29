"""固定资产变动单新增 /v1/co/fa/changes/create：请求校验、转发的字段、响应放行、审计、写入分类和 OpenAPI。桥是本地假桥。"""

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

_PATH = "/v1/co/fa/changes/create"
_BODY = {"card": "00001", "change_type": 1, "value": "0.01", "reason": "示例原值增加"}


class _FaBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        if payload.get("dry_run") is True:
            head = {"ok": True, "dry_run": True, "mode": "validate", "action": "fa_change_create", "docs": []}
            return dict(head, detail={"fa_change": {"card": "00001", "change_type": 1}})
        return {
            "ok": True,
            "card": "00001",
            "asset_no": "A900001",
            "change_no": "00024",
            "change_type": payload["change_type"],
            "period": 9,
            "version": 580,
            "bridge_extra": "kept",
        }


def _post(fake: FakeBridge, **extra):
    return _client(fake).post(_PATH, json=_auth(**{**_BODY, **extra}))


def test_forwards_fields_and_keeps_bridge_fields() -> None:
    fake = _FaBridge()
    ok = _post(fake, site_after="示例库", handler="op001", currency="USD", exchange_rate=6.5)
    assert ok.status_code == 200, ok.text
    path, sent = fake.calls[-1]
    assert path == "/v1/fa/changes/create"
    assert sent["card"] == "00001" and sent["change_type"] == 1 and sent["value"] == "0.01"
    assert sent["reason"] == "示例原值增加" and sent["site_after"] == "示例库" and sent["exchange_rate"] == 6.5
    assert "asset_no" not in sent and "depts" not in sent
    body = ok.json()
    assert body["change_no"] == "00024" and body["version"] == 580 and body["bridge_extra"] == "kept"


def test_asset_no_is_forwarded() -> None:
    fake = _FaBridge()
    body = {k: v for k, v in _BODY.items() if k not in ("card", "change_type")}
    ok = _client(fake).post(_PATH, json=_auth(**body, asset_no="A900001", change_type=11))
    assert ok.status_code == 200, ok.text
    sent = fake.calls[-1][1]
    assert sent["asset_no"] == "A900001" and sent["change_type"] == 11 and "card" not in sent


def test_sends_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        client.post(_PATH, json=_auth(**_BODY))
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co/v1/fa/changes/create")
    assert set(sent) == _sealed("card", "change_type", "value", "reason", "caller", "caller_trust")
    assert _SECRET not in raw.decode("utf-8")


_REJECTS = (
    {**_BODY, "asset_no": "A900001"},
    {k: v for k, v in _BODY.items() if k != "card"},
    {**_BODY, "change_type": 0},
    {**_BODY, "change_type": 14},
    {**_BODY, "change_type": "1"},
    {k: v for k, v in _BODY.items() if k != "value"},
    {**_BODY, "value": "0"},
    {**_BODY, "value": "1.234"},
    {**_BODY, "value": "-5"},
    {**_BODY, "reason": ""},
    {**_BODY, "reason": "x" * 201},
    {**_BODY, "reason": "a\nb"},
    {k: v for k, v in _BODY.items() if k != "reason"},
    {**_BODY, "depts": [{"dept": "D901", "scale": 1}]},
    {**_BODY, "exchange_rate": 2},
    {**_BODY, "currency": "USD", "exchange_rate": 0},
    {**_BODY, "unknown": 1},
)


@pytest.mark.parametrize("body", _REJECTS)
def test_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_auth(**body))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


_VALUES = (
    (1, "0.01"),
    (2, "10"),
    (11, "100.5"),
    (4, "1002"),
    (5, "0"),
    (5, "100.50"),
    (6, "999"),
    (7, "A_1.b-2"),
    (9, "0.00"),
    (8, "1001"),
    (8, "1001.25"),
    (9, "500.01"),
    (10, "10"),
)
_BAD_VALUES = (
    (4, ""),
    (4, "1<2"),
    (4, "1" * 21),
    (7, "10 01"),
    (10, "类别"),
    (5, "-0.01"),
    (5, "0.001"),
    (6, "0"),
    (6, "1000"),
    (6, "012"),
    (6, "1.5"),
    (9, "-1"),
    (9, "5%"),
    (1, "0"),
    (2, "x"),
    (11, "0.00"),
    (8, "0"),
    (8, "1.234"),
    (8, "1" * 13),
)


@pytest.mark.parametrize(("kind", "value"), _VALUES)
def test_supported_types_forward_the_value(kind: int, value: str) -> None:
    fake = _FaBridge()
    ok = _post(fake, change_type=kind, value=value)
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["value"] == value


@pytest.mark.parametrize(("kind", "value"), _BAD_VALUES)
def test_bad_value_for_the_type_does_not_call(kind: int, value: str) -> None:
    fake = FakeBridge()
    denied = _post(fake, change_type=kind, value=value)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


@pytest.mark.parametrize("kind", (4, 5, 6, 7, 8, 9, 10))
def test_supported_types_require_a_value(kind: int) -> None:
    fake = FakeBridge()
    body = {k: v for k, v in _BODY.items() if k != "value"}
    denied = _client(fake).post(_PATH, json=_auth(**{**body, "change_type": kind}))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


@pytest.mark.parametrize("kind", (3, 12, 13))
def test_other_types_are_left_to_the_bridge(kind: int) -> None:
    """不支持的类型由桥回 409，API 不替它拒绝，也不要求 value。"""
    fake = _FaBridge()
    fake.error = ApiError(409, "state_mismatch", "该变动类型暂不支持经接口办理，请在 U8 客户端操作")
    body = {k: v for k, v in _BODY.items() if k != "value"}
    denied = _client(fake).post(_PATH, json=_auth(**{**body, "change_type": kind}))
    assert denied.status_code == 409
    assert denied.json()["error"]["code"] == "state_mismatch"
    assert fake.calls[-1][1]["change_type"] == kind


def test_work_fields_are_forwarded_for_method_change() -> None:
    fake = _FaBridge()
    ok = _post(fake, change_type=7, value="4", work_total=1000, work_unit="小时", work_done="10")
    assert ok.status_code == 200, ok.text
    sent = fake.calls[-1][1]
    assert (sent["work_total"], sent["work_unit"], sent["work_done"]) == (1000, "小时", "10")
    plain = _post(fake, change_type=7, value="1")
    assert plain.status_code == 200, plain.text
    assert not set(fake.calls[-1][1]) & {"work_total", "work_unit", "work_done"}


@pytest.mark.parametrize(
    "extra",
    (
        {"change_type": 8, "value": "1001", "work_unit": "小时"},
        {"change_type": 8, "value": "1001", "work_total": 1001},
        {"change_type": 8, "value": "1001", "work_done": 0},
        {"change_type": 1, "work_done": 1},
        {"change_type": 7, "value": "4", "work_total": 0, "work_unit": "小时"},
        {"change_type": 7, "value": "4", "work_total": "1.234", "work_unit": "小时"},
        {"change_type": 7, "value": "4", "work_total": 1000, "work_unit": "小时", "work_done": -1},
        {"change_type": 7, "value": "4", "work_total": 1000, "work_unit": "x" * 11},
        {"change_type": 7, "value": "4", "work_total": 1000, "work_unit": " "},
        {"change_type": 7, "value": "4", "work_total": True, "work_unit": "小时"},
    ),
)
def test_bad_work_fields_do_not_call(extra: dict) -> None:
    fake = FakeBridge()
    denied = _post(fake, **extra)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


def test_dry_run_returns_the_preview() -> None:
    fake = _FaBridge()
    ok = _post(fake, dry_run=True)
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["dry_run"] is True
    body = ok.json()
    assert body["mode"] == "validate"
    assert body["detail"]["fa_change"]["card"] == "00001"


def test_audit_names_the_card_and_type(capsys) -> None:
    ok = _post(_FaBridge())
    assert ok.status_code == 200, ok.text
    out = capsys.readouterr().out
    assert _SECRET not in out
    assert audit_line(out, _PATH)["action"].endswith("#00001:1")


@pytest.mark.parametrize(
    ("status", "code"),
    (
        (404, "not_found"),
        (409, "period_closed"),
        (409, "state_mismatch"),
        (409, "u8_rejected"),
        (403, "no_permission"),
        (403, "account_read_only"),
        (504, "outcome_unknown"),
    ),
)
def test_bridge_errors_pass_through(status: int, code: str) -> None:
    fake = _FaBridge()
    fake.error = ApiError(status, code, "本期新增的资产请直接修改卡片")
    denied = _post(fake)
    assert denied.status_code == status
    assert denied.json()["error"]["code"] == code


def test_write_class_and_access() -> None:
    assert RULES["fa/changes/create"] == ("fa_card", "fa_change")
    assert ACCESS["co:fa/changes/create"] == WRITE


def test_in_openapi_as_write() -> None:
    op = _spec()["paths"][_PATH]["post"]
    assert op["summary"] == "新增固定资产变动单"
    assert op["operationId"] == "coFaChangeCreate"
    assert op["tags"] == ["固定资产"]
    assert "权限：写" in op["description"]
    assert "FA1602" in op["description"]
    assert "fa_change" in op["description"]
