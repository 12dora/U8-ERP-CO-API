"""销售毛利分析 /v1/co/reports/sales_margin：请求模型的取值校验、转发的字段、提前拒绝、权限和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_sales_margin import (
    SALES_MARGIN_DOC,
    SALES_MARGIN_SUMMARY,
    SalesMarginIn,
    SalesMarginOut,
)

_PATH = "/v1/co/reports/sales_margin"
_LOGIN = {"acc": "801", "operator": "op001", "password": "x"}
_MIN = {"date_from": "2026-01-01"}
_FULL = {
    "date_from": "2026-01-01",
    "date_to": "2026-03-31",
    "group_by": ["inventory", "person"],
    "customer": ["C900001"],
    "inv": ["I0001"],
    "inv_class": "01",
    "department": ["D901"],
    "person": ["P001"],
    "include_unverified": True,
    "limit": 1000,
}


def _model(**extra) -> SalesMarginIn:
    return SalesMarginIn(**_LOGIN, **{**_MIN, **extra})


def test_model_defaults_are_left_to_the_bridge() -> None:
    model = _model()
    assert model.date_from == "2026-01-01"
    for field in _FULL:
        if field != "date_from":
            assert getattr(model, field) is None


def test_model_accepts_every_field_and_empty_group_by() -> None:
    model = _model(**_FULL)
    assert model.group_by == ["inventory", "person"]
    assert model.include_unverified is True
    assert _model(group_by=[]).group_by == []
    assert _model(group_by=["customer", "inventory", "department", "person"]).group_by[-1] == "person"


def test_date_from_is_required() -> None:
    with pytest.raises(ValidationError):
        SalesMarginIn(**_LOGIN)


@pytest.mark.parametrize(
    "extra",
    (
        {"date_from": "2026-1-1"},
        {"date_from": "2026-02-30"},
        {"date_to": "x"},
        {"date_from": "2026-02-01", "date_to": "2026-01-01"},
        {"group_by": ["warehouse"]},
        {"group_by": ["customer", "customer"]},
        {"group_by": "customer"},
        {"group_by": ["customer", "inventory", "department", "person", "customer"]},
        {"customer": []},
        {"customer": ["1"] * 21},
        {"inv": "I0001"},
        {"department": [" "]},
        {"person": []},
        {"inv_class": "0%"},
        {"include_unverified": "true"},
        {"limit": 0},
        {"limit": 1001},
        {"limit": "5"},
        {"after": "x"},
        {"cost_basis": "sale_out"},
    ),
)
def test_model_rejects_bad_values_and_unknown_fields(extra: dict) -> None:
    with pytest.raises(ValidationError):
        _model(**extra)


def test_out_keeps_unknown_bridge_fields() -> None:
    out = SalesMarginOut(ok=True, items=[{"customer_code": "C900001", "gross": None, "x": 1}], totals={"lines": 0}, extra=3)
    dumped = out.model_dump()
    assert dumped["items"][0]["x"] == 1
    assert dumped["extra"] == 3


def test_doc_constants_are_chinese_text() -> None:
    assert SALES_MARGIN_SUMMARY == "销售毛利分析"
    for word in ("毛利", "取不到成本", "limit"):
        assert word in SALES_MARGIN_DOC
    assert len(SALES_MARGIN_DOC) <= 200


def test_sales_margin_forwards_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        for body, keys in (
            (_auth(**_MIN), _sealed(*_MIN)),
            (_auth(**_FULL), _sealed(*_FULL)),
        ):
            response = client.post(_PATH, json=body)
            assert response.status_code == 200, response.text
            method, seen, raw = server.httpd.hits[-1]
            assert method == "POST"
            assert seen == "/u8co/v1/reports/sales_margin"
            assert set(json.loads(raw)) == keys
            assert _SECRET.encode() not in raw


@pytest.mark.parametrize(
    "extra",
    ({"date_from": "x"}, {"group_by": ["warehouse"]}, {"limit": 1001}, {"date_to": "2025-01-01"}, {"cost_basis": "sale_out"}),
)
def test_sales_margin_invalid_body_does_not_call(extra: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_auth(**{**_MIN, **extra}))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_sales_margin_requires_date_from_before_calling() -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_auth())
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


class _MarginBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        row = {
            "customer_code": "C900001",
            "customer_name": "示例客户",
            "lines": 2,
            "amount": 100.0,
            "costed_amount": 0.0,
            "cogs": None,
            "gross": None,
            "gross_pct": None,
            "uncosted_lines": 2,
            "complete": False,
            "x": 1,
        }
        return {
            "ok": True,
            "date_from": "2026-01-01",
            "date_to": "2026-03-31",
            "group_by": ["customer"],
            "count": 1,
            "groups": 1,
            "truncated": False,
            "items": [row],
            "totals": {"lines": 2, "amount": 100.0, "cogs": None},
            "masked_fields": ["cogs", "gross"],
        }


def test_sales_margin_response_keeps_bridge_fields() -> None:
    body = _client(_MarginBridge()).post(_PATH, json=_auth(**_MIN)).json()
    assert body["groups"] == 1
    assert body["items"][0]["x"] == 1
    assert body["items"][0]["cogs"] is None
    assert body["items"][0]["complete"] is False
    assert body["totals"]["amount"] == 100.0
    assert body["masked_fields"] == ["cogs", "gross"]


def test_sales_margin_is_read_only_and_gated() -> None:
    assert ACCESS["co:reports/sales_margin"] == READ
    body = _auth(**_MIN)
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_PATH, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_PATH, json=body).status_code == 403
    outside = _client(fake).post(_PATH, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_PATH, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/sales_margin"


def test_sales_margin_openapi_entry() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == SALES_MARGIN_SUMMARY
    assert operation["operationId"] == "coReportSalesMargin"
    assert operation["tags"] == ["报表"]
    assert "权限：只读" in operation["description"]
