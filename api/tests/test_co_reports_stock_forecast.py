"""库存展望 /v1/co/reports/stock_forecast：请求模型的取值校验、转发的字段、提前拒绝、权限和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_stock_forecast import (
    STOCK_FORECAST_DOC,
    STOCK_FORECAST_SUMMARY,
    StockForecastIn,
    StockForecastOut,
)

_PATH = "/v1/co/reports/stock_forecast"
_LOGIN = {"acc": "801", "operator": "op001", "password": "x"}
_FULL = {
    "inv": ["I0001", "I0002"],
    "wh": ["W01"],
    "inv_class": "01",
    "date_to": "2026-12-31",
    "by_wh": False,
    "nonzero": False,
    "include_frozen": True,
    "timeline": True,
    "after": "STAxMDAwMQ",
    "limit": 100,
}


def _model(**extra) -> StockForecastIn:
    return StockForecastIn(**_LOGIN, **extra)


def test_model_defaults_are_left_to_the_bridge() -> None:
    model = _model()
    for field in _FULL:
        assert getattr(model, field) is None


def test_model_accepts_every_field() -> None:
    model = _model(**_FULL)
    assert model.inv == ["I0001", "I0002"]
    assert model.timeline is True
    assert model.limit == 100


@pytest.mark.parametrize(
    "extra",
    (
        {"inv": []},
        {"inv": ["1"] * 21},
        {"inv": ["a\tb"]},
        {"wh": "W01"},
        {"wh": [" "]},
        {"inv_class": "01%"},
        {"date_to": "2026-13-01"},
        {"date_to": "2026-02-30"},
        {"date_to": "tomorrow"},
        {"by_wh": "true"},
        {"nonzero": 1},
        {"include_frozen": "yes"},
        {"timeline": "true"},
        {"limit": 0},
        {"limit": 1001},
        {"limit": "10"},
        {"timeline": True, "limit": 101},
        {"after": ""},
        {"after": 123},
        {"after": True},
        {"after": "a b"},
        {"date_from": "2026-09-01"},
        {"group_by": "inventory"},
    ),
)
def test_model_rejects_bad_values_and_unknown_fields(extra: dict) -> None:
    with pytest.raises(ValidationError):
        _model(**extra)


def test_model_limits_are_inclusive() -> None:
    assert _model(limit=1).limit == 1
    assert _model(limit=1000).limit == 1000
    assert _model(timeline=True, limit=100).limit == 100
    assert _model(timeline=False, limit=1000).limit == 1000
    assert len(_model(inv=["1"] * 20, wh=["2"] * 20).inv) == 20


def test_out_keeps_unknown_bridge_fields() -> None:
    out = StockForecastOut(ok=True, items=[{"inv_code": "I0001", "available": 1.5, "x": 1}], next=None, extra=3)
    dumped = out.model_dump()
    assert dumped["items"][0]["x"] == 1
    assert dumped["extra"] == 3


def test_doc_constants_are_chinese_text() -> None:
    assert STOCK_FORECAST_SUMMARY == "库存展望"
    for word in ("可用量", "预计入库", "预计出库", "timeline"):
        assert word in STOCK_FORECAST_DOC
    assert len(STOCK_FORECAST_DOC) <= 200


def test_stock_forecast_forwards_exact_sealed_keys() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        for body, keys in (
            (_auth(), _sealed()),
            (_auth(**_FULL), _sealed(*_FULL)),
        ):
            response = client.post(_PATH, json=body)
            assert response.status_code == 200, response.text
            method, seen, raw = server.httpd.hits[-1]
            assert method == "POST"
            assert seen == "/u8co/v1/reports/stock_forecast"
            assert set(json.loads(raw)) == keys
            assert _SECRET.encode() not in raw


@pytest.mark.parametrize(
    "extra",
    ({"date_to": "2026-13-01"}, {"by_wh": "x"}, {"limit": 1001}, {"timeline": True, "limit": 101}, {"date_from": "2026-09-01"}),
)
def test_stock_forecast_invalid_body_does_not_call(extra: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_auth(**extra))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


class _ForecastBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        row = {
            "inv_code": "I0001",
            "wh_code": None,
            "on_hand": 0.0,
            "in_po": 10.0,
            "in_total": 10.0,
            "out_total": 0.0,
            "available": 10.0,
            "events": [{"date": "2026-12-01", "kind": "po", "qty_in": 10.0, "qty_out": 0.0, "balance": 10.0}],
            "x": 1,
        }
        return {
            "ok": True,
            "date_to": "2026-12-08",
            "by_wh": True,
            "sale_order_checked": False,
            "mo_state_checked": False,
            "items": [row],
            "next": None,
            "totals": {"rows": 1, "on_hand": 0.0, "in_total": 10.0, "out_total": 0.0, "available": 10.0},
        }


def test_stock_forecast_response_keeps_bridge_fields() -> None:
    body = _client(_ForecastBridge()).post(_PATH, json=_auth()).json()
    assert body["date_to"] == "2026-12-08"
    assert body["items"][0]["x"] == 1
    assert body["items"][0]["wh_code"] is None
    assert body["items"][0]["events"][0]["balance"] == 10.0
    assert body.get("next") is None
    assert body["totals"]["available"] == 10.0


def test_stock_forecast_is_read_only_and_gated() -> None:
    assert ACCESS["co:reports/stock_forecast"] == READ
    body = _auth()
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_PATH, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_PATH, json=body).status_code == 403
    outside = _client(fake).post(_PATH, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_PATH, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/stock_forecast"


def test_stock_forecast_openapi_entry() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["summary"] == STOCK_FORECAST_SUMMARY
    assert operation["operationId"] == "coReportStockForecast"
    assert operation["tags"] == ["报表"]
    assert "权限：只读" in operation["description"]
