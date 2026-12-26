"""限额领料单（limit_issue）在 API 层放行并原样转给桥；锁定字段、负的计划数量、生单被拒绝。"""

from __future__ import annotations

import pytest
from tests.support import make_client
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client

_KIND = "limit_issue"
_HEAD = {"planDate": "2026-09-28", "cPSPCode": "P0001", "Quantity": 1}
_LINES = [{"cInvCode": "I0001", "cWhCode": "W01", "iPlanQuantity": 5}, {"cInvCode": "I0002", "cWhCode": "W01"}]
_EDIT = [{"op": "update", "line_id": 7, "iPlanQuantity": 0}, {"op": "delete", "line_id": 8}]


def test_create_reaches_the_bridge_unchanged() -> None:
    fake = FakeBridge()
    made = _client(fake).post("/v1/co/vouchers/create", json=_auth(type=_KIND, head=_HEAD, lines=_LINES))
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["type"], sent["head"], sent["lines"]) == (_KIND, _HEAD, _LINES)


@pytest.mark.parametrize("route", ["update", "verify", "delete", "load", "close"])
def test_routes_are_allowed(route: str) -> None:
    extra = {"update": {"head": {"cMemory": "改"}, "lines": _EDIT}, "verify": {"action": "verify"}, "close": {"action": "open"}}
    fake = FakeBridge()
    done = _client(fake).post("/v1/co/vouchers/" + route, json=_auth(type=_KIND, id=9, **extra.get(route, {})))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["type"] == _KIND


@pytest.mark.parametrize(("route", "extra"), [("verify", {"action": "unverify"}), ("close", {"action": "close", "line_ids": [1]})])
def test_whole_document_only(route: str, extra: dict) -> None:
    fake = FakeBridge()
    done = _client(fake).post("/v1/co/vouchers/" + route, json=_auth(type=_KIND, id=9, **extra))
    assert done.status_code == 400, done.text
    assert fake.calls == []


@pytest.mark.parametrize("quantity", [-1, "x"])
def test_bad_plan_quantity_is_refused(quantity: object) -> None:
    fake = FakeBridge()
    line = {"cInvCode": "I0001", "cWhCode": "W01", "iPlanQuantity": quantity}
    made = _client(fake).post("/v1/co/vouchers/create", json=_auth(type=_KIND, head=_HEAD, lines=[line]))
    assert made.status_code == 400, made.text
    assert fake.calls == []


@pytest.mark.parametrize("key", ["cVouchCode", "cCloser", "intMaxCode"])
def test_locked_head_fields_are_refused(key: str) -> None:
    fake = FakeBridge()
    assert _client(fake).post("/v1/co/vouchers/update", json=_auth(type=_KIND, id=9, head={key: "X"})).status_code == 400
    assert fake.calls == []


def test_openapi_lists_the_type() -> None:
    schemas = make_client().get("/v1/openapi.json").json()["components"]["schemas"]
    for model in ("CoLoadIn", "CoCreateIn", "CoDeleteIn"):
        assert _KIND in schemas[model]["properties"]["type"]["enum"], model
    assert "deleted_docs" in schemas["CoDeleteOut"]["properties"]
