"""领料申请单（material_app）：读取、新增、修改、删除、审核、参照生产订单生单在 API 层放行并原样转给桥；
材料出库单可参照领料申请单（source_type=material_app）；不能关闭。"""

from __future__ import annotations

import pytest
from tests.support import make_client
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed
from tests.test_co_gl_arc import test_gl_arc_forwards_exact_sealed_keys as _forwards

_KIND = "material_app"
_CREATE = "/v1/co/vouchers/create"
_GEN = "/v1/co/vouchers/generate"
_HEAD = {"dDate": "2026-09-28", "cDepCode": "D901", "cRdCode": "103", "cMemo": "领料"}
_LINES = [{"cInvCode": "I0001", "iQuantity": 3, "cWhCode": "W01"}]
_EDIT = [{"op": "update", "line_id": 7, "iQuantity": 2}, {"op": "add", "cInvCode": "I0002", "iQuantity": 1}]


def _forward_cases() -> list[tuple[str, str, dict, set[str]]]:
    return [
        (_CREATE, "/v1/vouchers/create", _auth(type=_KIND, head=_HEAD, lines=_LINES), _sealed("type", "head", "lines")),
        ("/v1/co/vouchers/update", "/v1/vouchers/update", _auth(type=_KIND, id=9, lines=_EDIT), _sealed("type", "id", "lines")),
        ("/v1/co/vouchers/delete", "/v1/vouchers/delete", _auth(type=_KIND, id=9), _sealed("type", "id")),
        ("/v1/co/vouchers/load", "/v1/vouchers/load", _auth(type=_KIND, id=9), _sealed("type", "id")),
        ("/v1/co/vouchers/verify", "/v1/vouchers/verify", _auth(type=_KIND, id=9, action="verify"),
         _sealed("type", "id", "action")),
    ]


@pytest.mark.parametrize(("path", "bridge", "body", "keys"), _forward_cases())
def test_material_app_forwards_exact_keys(path: str, bridge: str, body: dict, keys: set[str]) -> None:
    _forwards(path, bridge, body, keys)


def test_material_app_create_reaches_the_bridge_unchanged() -> None:
    fake = FakeBridge()
    made = _client(fake).post(_CREATE, json=_auth(type=_KIND, head=_HEAD, lines=_LINES))
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["type"], sent["head"], sent["lines"]) == (_KIND, _HEAD, _LINES)


@pytest.mark.parametrize(
    "body",
    (
        _auth(type=_KIND, head=_HEAD, lines=[{"cInvCode": "I0001", "iQuantity": 0}]),
        _auth(type=_KIND, head=_HEAD, lines=[{"cInvCode": "I0001", "iQuantity": 1.0000001}]),
    ),
)
def test_material_app_create_rejects_before_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_CREATE, json=body)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


@pytest.mark.parametrize("head", ({"cHandler": "x"}, {"dVeriDate": "2026-09-28"}, {"ID": 1}))
def test_material_app_update_refuses_reserved_head(head: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post("/v1/co/vouchers/update", json=_auth(type=_KIND, id=9, head=head))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


def test_material_app_generates_from_production_order() -> None:
    fake = FakeBridge()
    body = _auth(type=_KIND, id=3, source_type="production_order", head={"cWhCode": "W01"},
                 lines=[{"source_line_id": 5, "quantity": 1}])
    made = _client(fake).post(_GEN, json=body)
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["type"], sent["id"], sent["lines"]) == (_KIND, 3, [{"source_line_id": 5, "quantity": 1}])


def test_material_app_generate_defaults_source_to_production_order() -> None:
    fake = FakeBridge()
    body = _auth(type=_KIND, id=3, lines=[{"source_line_id": 5, "quantity": 1}])
    made = _client(fake).post(_GEN, json=body)
    assert made.status_code == 200, made.text
    assert made.json()["source_type"] == "production_order"


def test_material_out_generates_from_material_app() -> None:
    fake = FakeBridge()
    body = _auth(type="material_out", id=3, source_type=_KIND, head={"cWhCode": "W01", "cRdCode": "103"},
                 lines=[{"source_line_id": 5, "quantity": 1}])
    made = _client(fake).post(_GEN, json=body)
    assert made.status_code == 200, made.text
    assert fake.calls[-1][1]["source_type"] == _KIND


def test_material_app_generate_refuses_other_sources_and_allows_close() -> None:
    fake = FakeBridge()
    client = _client(fake)
    made = client.post(_GEN, json=_auth(type=_KIND, id=3, source_type="sale_order",
                                        lines=[{"source_line_id": 5, "quantity": 1}]))
    assert made.status_code == 400, made.text
    assert fake.calls == []
    closed = client.post("/v1/co/vouchers/close", json=_auth(type=_KIND, id=9, action="close", line_ids=[1]))
    assert closed.status_code == 200, closed.text
    assert fake.calls[-1][1]["line_ids"] == [1]


def test_openapi_lists_material_app() -> None:
    schemas = make_client().get("/v1/openapi.json").json()["components"]["schemas"]
    for model in ("CoLoadIn", "CoCreateIn", "CoDeleteIn"):
        assert _KIND in schemas[model]["properties"]["type"]["enum"], model
