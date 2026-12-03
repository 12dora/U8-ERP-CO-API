"""按显示模板读取单据 /v1/co/vouchers/view、显示模板结构 /v1/co/meta/view：转发的字段、提前拒绝、读权限、
响应放行和 OpenAPI。假桥在本机，名称都是示例。"""

from __future__ import annotations

import json

import pytest
from tests.support import base_claims
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ

_VIEW = "/v1/co/vouchers/view"
_BRIDGE = "/v1/vouchers/view"


def test_view_forwards_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(_VIEW, json=_auth(type="qm_product_check", id=7))
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co" + _BRIDGE
    assert set(sent) == _sealed("type", "id")
    assert (sent["type"], sent["id"]) == ("qm_product_check", 7)
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize(
    "body",
    (
        _auth(type="qm_product_check"),
        _auth(id=7),
        _auth(type="nope", id=7),
        _auth(type="qm_product_check", id=0),
        _auth(type="qm_product_check", id=2147483648),
        _auth(type="qm_product_check", id=7, vt_id=354),
    ),
)
def test_view_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_VIEW, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


class _ViewBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        head = [
            {"name": "ccheckcode", "label": "单据编号", "value": "DEMO-001"},
            {"name": "ibatchchkresult", "label": "示例标题", "value": 0, "display": "接收"},
            {"name": "fquantity", "label": "示例数量", "value": 1.5},
            {"name": "ddate", "label": "示例日期", "value": "2026-09-28"},
        ]
        return {
            "ok": True, "type": "qm_product_check", "id": 7, "code": "DEMO-001", "vt_id": 354, "vt_name": "示例模板",
            "head": head, "columns": [{"name": "cchkguidename", "label": "示例标题"}],
            "lines": [{"cchkguidename": "文本A"}], "skipped": 2, "truncated": False, "masked_fields": ["icost"],
            "extra": 1,
        }


def test_view_response_keeps_bridge_fields() -> None:
    body = _client(_ViewBridge()).post(_VIEW, json=_auth(type="qm_product_check", id=7)).json()
    assert (body["vt_id"], body["vt_name"], body["code"]) == (354, "示例模板", "DEMO-001")
    assert body["head"][1]["display"] == "接收"
    assert body["head"][2]["value"] == 1.5
    assert body["columns"] == [{"name": "cchkguidename", "label": "示例标题"}]
    assert body["lines"] == [{"cchkguidename": "文本A"}]
    assert (body["skipped"], body["truncated"], body["masked_fields"]) == (2, False, ["icost"])
    assert body["extra"] == 1


def test_view_is_read_only_and_gated() -> None:
    body = _auth(type="qm_incoming_reject", id=1)
    assert ACCESS["co:vouchers/view"] == READ
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_VIEW, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_VIEW, json=body).status_code == 403
    outside = _client(fake).post(_VIEW, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_VIEW, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == _BRIDGE


def test_view_openapi() -> None:
    operation = _spec()["paths"][_VIEW]["post"]
    assert operation["summary"] == "按显示模板读取单据"
    assert operation["operationId"] == "coVoucherView"
    assert "权限：只读" in operation["description"]
    assert operation["tags"] == ["单据读取"]


_META = "/v1/co/meta/view"
_META_BRIDGE = "/v1/meta/view"


def test_meta_view_forwards_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(_META, json=_auth(type="qm_product_check"))
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co" + _META_BRIDGE
    assert set(sent) == _sealed("type")
    assert sent["type"] == "qm_product_check"
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize(
    "body",
    (
        _auth(),
        _auth(type="nope"),
        _auth(type="qm_product_check", id=7),
        _auth(type="qm_product_check", vt_id=354),
    ),
)
def test_meta_view_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_META, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


class _MetaViewBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        template = {
            "vt_id": 9001,
            "vt_name": "示例模板",
            "head": [{"name": "ccheckcode", "label": "示例标题", "enum": False}],
            "columns": [{"name": "cchkguidename", "label": "示例列", "enum": True}],
            "skipped": 1,
        }
        return {
            "ok": True, "type": "qm_product_check", "card": "QM04", "default_vt": 9001,
            "templates": [template], "masked_fields": ["icost"], "extra": 1,
        }


def test_meta_view_response_keeps_bridge_fields() -> None:
    body = _client(_MetaViewBridge()).post(_META, json=_auth(type="qm_product_check")).json()
    assert (body["card"], body["default_vt"]) == ("QM04", 9001)
    template = body["templates"][0]
    assert (template["vt_id"], template["vt_name"], template["skipped"]) == (9001, "示例模板", 1)
    assert template["head"] == [{"name": "ccheckcode", "label": "示例标题", "enum": False}]
    assert template["columns"][0]["enum"] is True
    assert body["masked_fields"] == ["icost"]
    assert body["extra"] == 1


def test_meta_view_is_read_only_and_gated() -> None:
    body = _auth(type="qm_incoming_reject")
    assert ACCESS["co:meta/view"] == READ
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_META, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_META, json=body).status_code == 403
    outside = _client(fake).post(_META, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_META, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == _META_BRIDGE


def test_meta_view_openapi() -> None:
    operation = _spec()["paths"][_META]["post"]
    assert operation["summary"] == "显示模板结构"
    assert operation["operationId"] == "coMetaView"
    assert "权限：只读" in operation["description"]
    assert operation["tags"] == ["单据读取"]
