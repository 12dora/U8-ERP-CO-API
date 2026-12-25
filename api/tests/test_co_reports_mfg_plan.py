"""生产订单子件明细 /v1/co/reports/mo_allocations 和用料检查 /v1/co/reports/material_check：
模型校验、转发的字段、提前拒绝、响应字段原样返回、权限。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_mfg import MaterialCheckOut, MoAllocationsOut

_R = "/v1/co/reports/"
_ITEMS = [{"inv": "9909001", "qty": 100}]
_BODY = {"mo_allocations": {}, "material_check": {"items": _ITEMS}}


def _fwd(name: str, body: dict) -> tuple:
    return (_R + name, "/v1/reports/" + name, _auth(**body), _sealed(*body))


_FORWARD = (
    _fwd("mo_allocations", {}),
    _fwd(
        "mo_allocations",
        {
            "date_field": "start", "date_from": "2026-09-01", "date_to": "2026-09-30", "inv": ["9909001"],
            "comp": ["9909002"], "mo_code": "MO0001", "dept": "D901", "wh": "W01", "mo_class": "nonstandard",
            "status": ["open"], "only_open": True, "include_stock": True, "only_short": True, "stock_wh": ["W01"],
            "after": "abc", "limit": 1000,
        },
    ),
    _fwd("mo_lines", {"date_from": "2026-09-01", "wh": "W01", "mo_class": "standard"}),
    _fwd("material_check", {"items": _ITEMS}),
    _fwd(
        "material_check",
        {"items": _ITEMS, "levels": 10, "as_of": "2026-09-01", "date_to": "2026-09-30", "stock_wh": ["W01"]},
    ),
)

_REJECTS = tuple(
    (_R + name, _auth(**body))
    for name, body in (
        ("mo_allocations", {"date_from": "2026-09-02", "date_to": "2026-09-01"}),
        ("mo_allocations", {"only_short": True}),
        ("mo_allocations", {"stock_wh": ["W01"]}),
        ("mo_allocations", {"date_field": "due"}),
        ("mo_allocations", {"mo_class": "rework"}),
        ("mo_allocations", {"limit": 1001}),
        ("material_check", {}),
        ("material_check", {"items": []}),
        ("material_check", {"items": [{"inv": "9909001", "qty": 0}]}),
        ("material_check", {"items": [{"inv": "9909001", "qty": "1"}]}),
        ("material_check", {"items": [{"inv": "9909001", "qty": 1.1234567}]}),
        ("material_check", {"items": [{"inv": "9909001", "qty": 1, "x": 1}]}),
        ("material_check", {"items": _ITEMS, "levels": 11}),
    )
)


@pytest.mark.parametrize(("path", "bridge", "body", "keys"), _FORWARD)
def test_reports_forward_exact_sealed_keys(path: str, bridge: str, body: dict, keys: set[str]) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(path, json=body)
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co" + bridge
    assert set(sent) == keys


@pytest.mark.parametrize(("path", "body"), _REJECTS)
def test_reports_invalid_body_does_not_call(path: str, body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(path, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_out_models_keep_bridge_fields() -> None:
    rows = MoAllocationsOut(ok=True, items=[{"shortage": None, "x": 1}], next="abc", y=2)
    assert rows.items[0]["x"] == 1
    assert rows.model_dump()["y"] == 2
    check = MaterialCheckOut(ok=True, items=[{"shortage": 1.5}], no_bom=["9909003"], truncated=False)
    assert check.no_bom == ["9909003"]


@pytest.mark.parametrize("name", tuple(_BODY))
def test_reports_are_read_only_and_gated(name: str) -> None:
    assert ACCESS["co:reports/" + name] == READ
    body = _auth(**_BODY[name])
    fake = FakeBridge()
    assert _client(fake, claims=base_claims()).post(_R + name, json=body).status_code == 403
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_R + name, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/" + name
