"""成本明细报表 /v1/co/reports/cost_finished、cost_wip：模型校验（必填期间、最多 3 个期间、上限、未知字段）、
转发的字段、提前拒绝、响应字段原样返回、权限和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_ca_detail import (
    COST_FINISHED_DOC,
    COST_FINISHED_SUMMARY,
    COST_WIP_DOC,
    COST_WIP_SUMMARY,
    CostFinishedIn,
    CostFinishedOut,
    CostWipIn,
    CostWipOut,
)

_R = "/v1/co/reports/"
_NAMES = ("cost_finished", "cost_wip")
_LOGIN = {"acc": "801", "operator": "op001", "password": "pw"}
_PERIOD = {"fiscal_year": 2026, "period_from": 8, "period_to": 8}
_PERIOD_KEYS = ("fiscal_year", "period_from", "period_to")
_ALL_KEYS = (*_PERIOD_KEYS, "inv", "mo_code", "cost_center", "by", "include_zero", "after", "limit")
_FULL = {
    "fiscal_year": 2026,
    "period_from": 6,
    "period_to": 8,
    "inv": ["9909001", "9909002"],
    "mo_code": "MO-001",
    "cost_center": "D901",
    "by": "element",
    "include_zero": True,
    "after": "MjAyNjA4",
    "limit": 2000,
}


def _body(**extra) -> dict:
    return _auth(**{**_PERIOD, **extra})


_REJECTS = (
    _auth(),
    _auth(period_from=8, period_to=8),
    _auth(fiscal_year=2026, period_to=8),
    _auth(fiscal_year=2026, period_from=8),
    _body(period_from=0),
    _body(period_to=13),
    _body(period_from=9),
    _body(period_from=5),
    _body(period_from="8"),
    _body(fiscal_year=1999),
    _body(inv=[]),
    _body(inv=["I"] * 21),
    _body(inv="9909001"),
    _body(mo_code=" "),
    _body(mo_code="M" * 61),
    _body(cost_center="D" * 41),
    _body(cost_center=1),
    _body(by="month"),
    _body(include_zero="true"),
    _body(limit=0),
    _body(limit=2001),
    _body(limit="5"),
    _body(after=""),
    _body(period=8),
    _body(inv_class="01"),
)


@pytest.mark.parametrize("model", (CostFinishedIn, CostWipIn))
def test_in_defaults_and_values(model: type) -> None:
    minimal = model(**_LOGIN, **_PERIOD)
    assert (minimal.inv, minimal.mo_code, minimal.cost_center, minimal.by) == (None, None, None, None)
    assert (minimal.include_zero, minimal.after, minimal.limit) == (None, None, None)
    full = model(**_LOGIN, **_FULL)
    assert (full.period_from, full.period_to, full.by, full.limit) == (6, 8, "element", 2000)
    assert full.include_zero is True


@pytest.mark.parametrize("model", (CostFinishedIn, CostWipIn))
@pytest.mark.parametrize(
    "values",
    (
        {},
        {"fiscal_year": 2026, "period_from": 8},
        {"period_from": 8, "period_to": 8},
        {**_PERIOD, "period_from": 9},
        {**_PERIOD, "period_from": 5},
        {**_PERIOD, "by": "month"},
        {**_PERIOD, "limit": 2001},
        {**_PERIOD, "unknown": 1},
    ),
)
def test_in_rejects(model: type, values: dict) -> None:
    with pytest.raises(ValidationError):
        model(**_LOGIN, **values)


@pytest.mark.parametrize("model", (CostFinishedOut, CostWipOut))
def test_out_models_keep_bridge_fields(model: type) -> None:
    out = model(ok=True, fiscal_year=2026, items=[], totals={"count": 0, "elements": {}}, next=None, extra_field=True)
    dumped = out.model_dump()
    assert dumped["totals"]["count"] == 0
    assert dumped["next"] is None
    assert dumped["extra_field"] is True


def test_summaries_and_docs_are_filled() -> None:
    assert (COST_FINISHED_SUMMARY, COST_WIP_SUMMARY) == ("完工产品成本明细", "在产品成本明细")
    for doc in (COST_FINISHED_DOC, COST_WIP_DOC):
        assert "合计只在第一页返回" in doc
        assert "每个期间、成本核算对象、批号计一次" in doc
    for word in ("fin_qty", "fin_amt", "unit_amt", "include_zero", "只查数据库"):
        assert word in COST_FINISHED_DOC
    for word in ("wip_amt", "wip_qty", "wip_hours", "include_zero", "只查数据库"):
        assert word in COST_WIP_DOC


@pytest.mark.parametrize("name", _NAMES)
@pytest.mark.parametrize(
    ("body", "keys"),
    ((_body(), _sealed(*_PERIOD_KEYS)), (_auth(**_FULL), _sealed(*_ALL_KEYS))),
)
def test_ca_detail_forwards_exact_sealed_keys(name: str, body: dict, keys: set[str]) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(_R + name, json=body)
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co/v1/reports/" + name
    assert set(sent) == keys
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize("name", _NAMES)
@pytest.mark.parametrize("body", _REJECTS)
def test_ca_detail_invalid_body_does_not_call(name: str, body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_R + name, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


class _DetailBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        row = {
            "period": "2026-08",
            "object_id": 12,
            "inv_code": "9909001",
            "mo_code": None,
            "element": "0",
            "item_code": "9909002",
            "fin_amt": 25.5,
            "unit_amt": None,
        }
        return {
            "ok": True,
            "fiscal_year": 2026,
            "period_from": 8,
            "period_to": 8,
            "by": "item",
            "include_zero": False,
            "items": [row],
            "next": None,
            "totals": {"count": 1, "fin_amt": 25.5, "elements": {"0": 25.5}},
            "element_names": {"0": "材料费用"},
        }


def test_ca_detail_response_keeps_bridge_fields() -> None:
    body = _client(_DetailBridge()).post(_R + "cost_finished", json=_body()).json()
    assert body["items"][0]["fin_amt"] == 25.5
    assert body["items"][0]["item_code"] == "9909002"
    assert body["totals"]["elements"] == {"0": 25.5}
    assert body["element_names"] == {"0": "材料费用"}


class _LaterPageBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        return {"ok": True, "items": [{"period": "2026-08", "object_id": 13}], "next": None}


def test_ca_detail_later_page_has_no_totals() -> None:
    body = _client(_LaterPageBridge()).post(_R + "cost_finished", json=_body(after="MjAyNjA4")).json()
    assert body["items"][0]["object_id"] == 13
    assert "totals" not in body
    assert "element_names" not in body


@pytest.mark.parametrize("name", _NAMES)
def test_ca_detail_is_read_only_and_gated(name: str) -> None:
    assert ACCESS[f"co:reports/{name}"] == READ
    path = _R + name
    body = _body()
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(path, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(path, json=body).status_code == 403
    outside = _client(fake).post(path, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(path, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/" + name


@pytest.mark.parametrize(
    ("name", "summary", "operation_id", "schema"),
    (
        ("cost_finished", "完工产品成本明细", "coReportCostFinished", "CostFinishedIn"),
        ("cost_wip", "在产品成本明细", "coReportCostWip", "CostWipIn"),
    ),
)
def test_ca_detail_openapi(name: str, summary: str, operation_id: str, schema: str) -> None:
    spec = _spec()
    operation = spec["paths"][_R + name]["post"]
    assert operation["summary"] == summary
    assert operation["operationId"] == operation_id
    assert operation["tags"] == ["报表"]
    assert "权限：只读" in operation["description"]
    properties = spec["components"]["schemas"][schema]["properties"]
    assert set(_ALL_KEYS) <= set(properties)
    assert set(_PERIOD_KEYS) <= set(spec["components"]["schemas"][schema]["required"])
