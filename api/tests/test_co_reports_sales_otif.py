"""销售订单准时交付 /v1/co/reports/sales_otif：模型校验（缺省、上限、枚举、必填、未知字段）、转发的字段、提前拒绝、
响应字段原样返回、权限和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _enum, _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_sa import SALES_OTIF_DOC, SALES_OTIF_SUMMARY, SalesOtifIn, SalesOtifOut

_PATH = "/v1/co/reports/sales_otif"
_BRIDGE = "/v1/reports/sales_otif"
_LOGIN = {"acc": "801", "operator": "op001", "password": "pw"}
_FROM = {"date_from": "2026-09-01"}
_COUNTS = {
    "lines": 4,
    "shipped_lines": 2,
    "on_time": 1,
    "late": 1,
    "in_full_on_time": 1,
    "open_overdue": 1,
    "not_due": 1,
}

_FORWARD = (
    (_auth(**_FROM), ("date_from",)),
    (
        _auth(
            date_to="2026-09-30",
            customer=["C900001", "C900002"],
            inv=["A0001"],
            group_by="none",
            basis="out",
            overdue_limit=200,
            **_FROM,
        ),
        ("date_from", "date_to", "customer", "inv", "group_by", "basis", "overdue_limit"),
    ),
)

_REJECTS = (
    _auth(),
    _auth(date_from="2026-9-1"),
    _auth(date_from="2026-02-30"),
    _auth(date_to="2026-08-31", **_FROM),
    _auth(group_by="inventory", **_FROM),
    _auth(group_by=["customer"], **_FROM),
    _auth(basis="invoice", **_FROM),
    _auth(overdue_limit=0, **_FROM),
    _auth(overdue_limit=201, **_FROM),
    _auth(overdue_limit="5", **_FROM),
    _auth(customer="C900001", **_FROM),
    _auth(customer=[], **_FROM),
    _auth(inv=["I"] * 21, **_FROM),
    _auth(person=["P900001"], **_FROM),
    _auth(limit=10, **_FROM),
)


def test_sales_otif_defaults_and_values() -> None:
    minimal = SalesOtifIn(**_LOGIN, **_FROM)
    assert minimal.date_to is None
    assert minimal.group_by is None
    assert minimal.basis is None
    assert minimal.overdue_limit is None
    full = SalesOtifIn(
        **_LOGIN,
        date_from="2026-09-01",
        date_to="2026-09-01",
        customer=["C900001"],
        inv=["A0001"],
        group_by="material",
        basis="out",
        overdue_limit=1,
    )
    assert full.group_by == "material"
    assert full.basis == "out"
    assert SalesOtifIn(**_LOGIN, group_by="none", **_FROM).group_by == "none"


@pytest.mark.parametrize(
    "extra",
    (
        {},
        {"date_from": "2026-09-31"},
        {"date_from": "2026-09-01", "date_to": "2026-02-30"},
        {"date_from": "2026-09-01", "date_to": "2026-08-31"},
        {"date_from": "2026-09-01", "group_by": "vendor"},
        {"date_from": "2026-09-01", "basis": "invoice"},
        {"date_from": "2026-09-01", "overdue_limit": 0},
        {"date_from": "2026-09-01", "overdue_limit": 201},
        {"date_from": "2026-09-01", "overdue_limit": 1.5},
        {"date_from": "2026-09-01", "overdue_limit": True},
        {"date_from": "2026-09-01", "customer": ["C"] * 21},
        {"date_from": "2026-09-01", "inv": "A0001"},
        {"date_from": "2026-09-01", "inv": ["a\tb"]},
        {"date_from": "2026-09-01", "as_of": "2026-09-30"},
    ),
)
def test_sales_otif_in_rejects(extra: dict) -> None:
    with pytest.raises(ValidationError):
        SalesOtifIn(**_LOGIN, **extra)


def test_sales_otif_out_keeps_bridge_fields() -> None:
    out = SalesOtifOut(ok=True, groups=[], overdue=[], overdue_total=0, as_of="2026-09-30", basis="ship", other=1)
    dumped = out.model_dump()
    assert dumped["other"] == 1
    assert dumped["basis"] == "ship"


def test_sales_otif_summary_and_doc() -> None:
    assert SALES_OTIF_SUMMARY == "销售订单准时交付"
    for word in ("basis", "in_full_on_time", "no_due_date", "overdue_total", "只查数据库"):
        assert word in SALES_OTIF_DOC


@pytest.mark.parametrize(("body", "keys"), _FORWARD)
def test_sales_otif_forwards_exact_sealed_keys(body: dict, keys: tuple[str, ...]) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(_PATH, json=body)
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co" + _BRIDGE
    assert set(sent) == _sealed(*keys)
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize("body", _REJECTS)
def test_sales_otif_invalid_body_does_not_call(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


class _OtifBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        row = {
            "so_code": "DEMO-001",
            "so_date": "2026-08-20",
            "customer_name": "文本A",
            "inv_code": "A0001",
            "qty": 5.0,
            "shipped_qty": 2.0,
            "due_date": "2026-09-01",
            "days_overdue": 3,
        }
        return {
            "ok": True,
            "as_of": "2026-09-04",
            "date_from": "2026-09-01",
            "date_to": None,
            "basis": "ship",
            "group_by": "customer",
            "groups": [dict(_COUNTS, customer_code="C900001", customer_name="文本A")],
            "truncated": False,
            "totals": dict(_COUNTS, no_due_date=2),
            "overdue": [row],
            "overdue_total": 1,
        }


def test_sales_otif_response_keeps_bridge_fields() -> None:
    body = _client(_OtifBridge()).post(_PATH, json=_auth(**_FROM)).json()
    assert body["groups"][0]["customer_code"] == "C900001"
    assert body["groups"][0]["in_full_on_time"] == 1
    assert body["totals"]["no_due_date"] == 2
    assert body["overdue"][0]["shipped_qty"] == 2.0
    assert body["overdue"][0]["due_date"] == "2026-09-01"
    assert body["overdue_total"] == 1
    assert body["basis"] == "ship"
    assert body.get("date_to") is None


def test_sales_otif_is_read_only_and_gated() -> None:
    assert ACCESS["co:reports/sales_otif"] == READ
    body = _auth(**_FROM)
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_PATH, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_PATH, json=body).status_code == 403
    outside = _client(fake).post(_PATH, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_PATH, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == _BRIDGE


def test_sales_otif_openapi() -> None:
    spec = _spec()
    operation = spec["paths"][_PATH]["post"]
    assert operation["summary"] == "销售订单准时交付"
    assert operation["operationId"] == "coReportSalesOtif"
    assert operation["tags"] == ["报表"]
    assert "权限：只读" in operation["description"]
    assert set(_enum(spec, "SalesOtifIn", "group_by")) == {"customer", "material", "none"}
    assert set(_enum(spec, "SalesOtifIn", "basis")) == {"ship", "out"}
