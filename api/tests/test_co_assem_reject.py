"""组装单、拆卸单（assembly / disassembly）与到货拒收单（arrival_reject）在 API 层放行并原样转给桥。

组装、拆卸：读取、新增、修改、删除、审核；不能关闭、生单。到货拒收单：读取、参照到货单生单、修改、删除、审核；不能新增、关闭。
"""

from __future__ import annotations

import pytest
from tests.support import make_client
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client

_KIT = ("assembly", "disassembly")
_HEAD = {"dAVDate": "2026-09-28", "cDepCode": "D901", "cAVMemo": "组装"}
_LINES = [
    {"cInvCode": "I0001", "cWhCode": "W01", "bAVType": "套件", "iAVQuantity": 1},
    {"cInvCode": "I0002", "cWhCode": "W01", "bAVType": "散件", "iAVQuantity": 2},
]
_EDIT = [{"op": "update", "line_id": 7, "iAVQuantity": 3}, {"op": "delete", "line_id": 8}]
_REJ = "arrival_reject"
_GEN_LINES = [{"source_line_id": 11, "quantity": 1}]


@pytest.mark.parametrize("kind", _KIT)
def test_kit_create_reaches_the_bridge_unchanged(kind: str) -> None:
    fake = FakeBridge()
    made = _client(fake).post("/v1/co/vouchers/create", json=_auth(type=kind, head=_HEAD, lines=_LINES))
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["type"], sent["head"], sent["lines"]) == (kind, _HEAD, _LINES)


@pytest.mark.parametrize("kind", _KIT)
@pytest.mark.parametrize("route", ["update", "verify", "delete", "load"])
def test_kit_routes_are_allowed(kind: str, route: str) -> None:
    extra = {"update": {"head": {"cAVMemo": "改"}, "lines": _EDIT}, "verify": {"action": "verify"}}.get(route, {})
    fake = FakeBridge()
    done = _client(fake).post("/v1/co/vouchers/" + route, json=_auth(type=kind, id=9, **extra))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["type"] == kind


@pytest.mark.parametrize("kind", _KIT)
def test_kit_bad_quantity_and_locked_fields_rejected(kind: str) -> None:
    fake = FakeBridge()
    client = _client(fake)
    bad = [dict(_LINES[0], iAVQuantity=0), _LINES[1]]
    assert client.post("/v1/co/vouchers/create", json=_auth(type=kind, head=_HEAD, lines=bad)).status_code == 400
    locked = _auth(type=kind, id=9, head={"cAVCode": "X1"})
    assert client.post("/v1/co/vouchers/update", json=locked).status_code == 400
    assert fake.calls == []


@pytest.mark.parametrize("kind", _KIT)
def test_kit_cannot_close_or_generate(kind: str) -> None:
    fake = FakeBridge()
    client = _client(fake)
    assert client.post("/v1/co/vouchers/close", json=_auth(type=kind, id=9, action="close")).status_code == 400
    made = client.post("/v1/co/vouchers/generate", json=_auth(type=kind, id=3, lines=_GEN_LINES))
    assert made.status_code == 400, made.text
    assert fake.calls == []


def test_reject_generate_from_arrival() -> None:
    fake = FakeBridge()
    body = _auth(type=_REJ, source_type="arrival", id=3, head={"cMemo": "拒收"}, lines=_GEN_LINES)
    made = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["type"], sent["source_type"], sent["lines"]) == (_REJ, "arrival", _GEN_LINES)


def test_reject_refuses_other_sources_create_and_close() -> None:
    fake = FakeBridge()
    client = _client(fake)
    po = _auth(type=_REJ, source_type="purchase_order", id=3, lines=_GEN_LINES)
    assert client.post("/v1/co/vouchers/generate", json=po).status_code == 400
    free = _auth(type=_REJ, head={"cVenCode": "V900001"}, lines=[{"cInvCode": "I0001", "iQuantity": 1}])
    assert client.post("/v1/co/vouchers/create", json=free).status_code == 400
    assert client.post("/v1/co/vouchers/close", json=_auth(type=_REJ, id=9, action="close")).status_code == 400
    added = _auth(type=_REJ, id=9, lines=[{"op": "add", "cInvCode": "I0001", "iQuantity": 1}])
    assert client.post("/v1/co/vouchers/update", json=added).status_code == 400
    assert fake.calls == []


@pytest.mark.parametrize("route", ["update", "verify", "delete", "load"])
def test_reject_routes_are_allowed(route: str) -> None:
    extra = {
        "update": {"lines": [{"op": "update", "line_id": 7, "iQuantity": 1}]},
        "verify": {"action": "unverify"},
    }.get(route, {})
    fake = FakeBridge()
    done = _client(fake).post("/v1/co/vouchers/" + route, json=_auth(type=_REJ, id=9, **extra))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["type"] == _REJ


def test_openapi_lists_new_types() -> None:
    schemas = make_client().get("/v1/openapi.json").json()["components"]["schemas"]
    for kind in _KIT:
        for model in ("CoLoadIn", "CoCreateIn", "CoDeleteIn"):
            assert kind in schemas[model]["properties"]["type"]["enum"], (kind, model)
    for model in ("CoLoadIn", "CoDeleteIn"):
        assert _REJ in schemas[model]["properties"]["type"]["enum"], model
    assert _REJ not in schemas["CoCreateIn"]["properties"]["type"]["enum"]
