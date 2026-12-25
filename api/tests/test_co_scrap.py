"""不合格品记录单（scrap_record）、不合格品处理单（scrap_disposal）在 API 层放行并原样转给桥；不能关闭、生单。"""

from __future__ import annotations

import pytest
from tests.support import make_client
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client

_KINDS = ("scrap_record", "scrap_disposal")
_HEAD = {"dDate": "2026-09-28", "cOutWhCode": "W01", "cORdCode": "202"}
_LINES = [{"cInvCode": "I0001", "iQuantity": 2, "cBatch": "B1"}, {"cInvCode": "I0002", "iQuantity": 1}]
_EDIT = [{"op": "update", "line_id": 7, "iQuantity": 3}, {"op": "delete", "line_id": 8}]


@pytest.mark.parametrize("kind", _KINDS)
def test_create_reaches_the_bridge_unchanged(kind: str) -> None:
    fake = FakeBridge()
    made = _client(fake).post("/v1/co/vouchers/create", json=_auth(type=kind, head=_HEAD, lines=_LINES))
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["type"], sent["head"], sent["lines"]) == (kind, _HEAD, _LINES)


@pytest.mark.parametrize("kind", _KINDS)
@pytest.mark.parametrize("route", ["update", "verify", "delete", "load"])
def test_routes_are_allowed(kind: str, route: str) -> None:
    extra = {"update": {"head": {"cMemo": "改"}, "lines": _EDIT}, "verify": {"action": "unverify"}}.get(route, {})
    fake = FakeBridge()
    done = _client(fake).post("/v1/co/vouchers/" + route, json=_auth(type=kind, id=9, **extra))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["type"] == kind


@pytest.mark.parametrize("kind", _KINDS)
@pytest.mark.parametrize("quantity", [0, -1])
def test_bad_quantity_is_refused(kind: str, quantity: int) -> None:
    fake = FakeBridge()
    line = {"cInvCode": "I0001", "iQuantity": quantity}
    made = _client(fake).post("/v1/co/vouchers/create", json=_auth(type=kind, head=_HEAD, lines=[line]))
    assert made.status_code == 400, made.text
    assert fake.calls == []


@pytest.mark.parametrize("kind", _KINDS)
def test_locked_fields_close_and_generate_are_refused(kind: str) -> None:
    fake = FakeBridge()
    client = _client(fake)
    for key in ("cSpCode", "cVerifyPerson"):
        assert client.post("/v1/co/vouchers/update", json=_auth(type=kind, id=9, head={key: "X"})).status_code == 400, key
    assert client.post("/v1/co/vouchers/close", json=_auth(type=kind, id=9, action="close")).status_code == 400
    lines = [{"source_line_id": 11, "quantity": 1}]
    assert client.post("/v1/co/vouchers/generate", json=_auth(type=kind, id=3, lines=lines)).status_code == 400
    assert fake.calls == []


def test_openapi_lists_the_types() -> None:
    schemas = make_client().get("/v1/openapi.json").json()["components"]["schemas"]
    for kind in _KINDS:
        for model in ("CoLoadIn", "CoCreateIn", "CoDeleteIn"):
            assert kind in schemas[model]["properties"]["type"]["enum"], (kind, model)
