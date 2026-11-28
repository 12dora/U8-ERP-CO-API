"""/v1/co/reports/cash_flow_detail、cash_flow_vouchers：请求模型（缺省、范围、未知字段）、转发的字段、提前拒绝、
权限和 OpenAPI；cash_flow 的未指定项目口径按科目档案的现金、银行标记说明。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_cashflow import (
    CashFlowDetailIn,
    CashFlowDetailOut,
    CashFlowVouchersIn,
    CashFlowVouchersOut,
)
from u8co_api.co_models_reports_fin import CASH_FLOW_DOC

_R = "/v1/co/reports/"
_NAMES = ("cash_flow_detail", "cash_flow_vouchers")
_MODELS = (CashFlowDetailIn, CashFlowVouchersIn)
_LOGIN = {"acc": "801", "operator": "op001", "password": "x"}
_FULL = {
    "fiscal_year": 2026,
    "period_from": 2,
    "period_to": 9,
    "include_unposted": True,
    "item": "01",
    "after": "YWJj",
    "limit": 1000,
}


@pytest.mark.parametrize("model", _MODELS)
def test_cash_line_models_leave_defaults_to_bridge(model) -> None:
    body = model(**_LOGIN)
    assert [getattr(body, key) for key in _FULL] == [None] * len(_FULL)
    full = model(**_LOGIN, **_FULL)
    assert {key: getattr(full, key) for key in _FULL} == _FULL


@pytest.mark.parametrize("model", _MODELS)
@pytest.mark.parametrize(
    "extra",
    (
        {"fiscal_year": 1999},
        {"period_from": 0},
        {"period_to": 13},
        {"period_from": 6, "period_to": 5},
        {"include_unposted": "no"},
        {"item": " "},
        {"item": "1" * 61},
        {"item": 1},
        {"after": ""},
        {"after": "a b"},
        {"after": "a" * 513},
        {"limit": 0},
        {"limit": 1001},
        {"limit": "5"},
        {"code": "801"},
    ),
)
def test_cash_line_models_reject(model, extra: dict) -> None:
    with pytest.raises(ValidationError):
        model(**_LOGIN, **extra)


def test_cash_line_outputs_keep_extra_bridge_fields() -> None:
    detail = CashFlowDetailOut(ok=True, items=[{"item": "01", "x": 1}], next=None, extra_field=7)
    assert detail.model_dump()["extra_field"] == 7 and detail.items == [{"item": "01", "x": 1}]
    vouchers = CashFlowVouchersOut(ok=True, items=[{"no": 1, "cash_items": []}], next="YWJj")
    assert vouchers.next == "YWJj" and vouchers.items == [{"no": 1, "cash_items": []}]


@pytest.mark.parametrize("name", _NAMES)
@pytest.mark.parametrize("extra", ({}, _FULL))
def test_cash_line_reports_forward_exact_sealed_keys(name: str, extra: dict) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(_R + name, json=_auth(**extra))
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co/v1/reports/" + name
    assert set(sent) == _sealed(*extra)
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize("name", _NAMES)
def test_cash_line_reports_invalid_body_does_not_call(name: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_R + name, json=_auth(period_from=6, period_to=5))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


@pytest.mark.parametrize("name", _NAMES)
def test_cash_line_reports_are_read_only_and_gated(name: str) -> None:
    assert ACCESS["co:reports/" + name] == READ
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_R + name, json=_auth()).status_code == 404
    assert _client(fake, claims=base_claims()).post(_R + name, json=_auth()).status_code == 403
    outside = _client(fake).post(_R + name, json=_auth(acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_R + name, json=_auth())
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/" + name


def test_cash_line_reports_openapi_paths_summaries_and_tags() -> None:
    spec = _spec()
    expected = {
        "cash_flow_detail": ("现金流量明细表", "coReportCashFlowDetail"),
        "cash_flow_vouchers": ("现金流量凭证查询", "coReportCashFlowVouchers"),
    }
    for name, (summary, operation_id) in expected.items():
        operation = spec["paths"][_R + name]["post"]
        assert operation["summary"] == summary
        assert operation["operationId"] == operation_id
        assert operation["tags"] == ["报表"]
        assert "权限：只读" in operation["description"]


def test_cash_flow_unassigned_follows_account_flags() -> None:
    assert "现金科目" in CASH_FLOW_DOC and "银行科目" in CASH_FLOW_DOC
    for code in ("1001", "1002", "1012"):
        assert code not in CASH_FLOW_DOC
