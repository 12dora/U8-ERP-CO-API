"""存货核算账表 /v1/co/reports/ia_journal、ia_ledger、ia_en_summary：模型校验（必填、范围、缺省、未知字段）、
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
from u8co_api.co_models_reports_ia import (
    IaEnSummaryIn,
    IaEnSummaryOut,
    IaJournalIn,
    IaJournalOut,
    IaLedgerIn,
    IaLedgerOut,
)

_R = "/v1/co/reports/"
_NAMES = ("ia_journal", "ia_ledger", "ia_en_summary")
_LOGIN = {"acc": "801", "operator": "op001", "password": "pw"}
_MONTH = {"fiscal_year": 2026, "period_from": 8, "period_to": 8}
_YEAR = {"fiscal_year": 2026, "period_from": 1, "period_to": 12}
_PERIOD_KEYS = ("fiscal_year", "period_from", "period_to")


def _fwd(name: str, body: dict, *keys: str) -> tuple:
    return (_R + name, "/v1/reports/" + name, body, _sealed(*_PERIOD_KEYS, *keys))


_FORWARD = (
    _fwd("ia_journal", _auth(**_MONTH)),
    _fwd(
        "ia_journal",
        _auth(**_YEAR, inv="9909001", wh="01", vou_type="01", date_from="2026-01-01", date_to="2026-12-31",
              after="YWJj", limit=1000),
        "inv", "wh", "vou_type", "date_from", "date_to", "after", "limit",
    ),
    _fwd("ia_ledger", _auth(**_MONTH, inv="9909001"), "inv"),
    _fwd(
        "ia_ledger",
        _auth(**_YEAR, inv="9909001", wh="01", batch="B1", after="YWJj", limit=1),
        "inv", "wh", "batch", "after", "limit",
    ),
    _fwd("ia_en_summary", _auth(**_MONTH)),
    _fwd(
        "ia_en_summary",
        _auth(**_YEAR, inv="9909001", wh="01", customer="C900001", bus_type="普通销售", by_wh=False,
              by_customer=False, nonzero=False, after="YWJj", limit=200),
        "inv", "wh", "customer", "bus_type", "by_wh", "by_customer", "nonzero", "after", "limit",
    ),
)

_REJECTS = (
    ("ia_journal", _auth()),
    ("ia_journal", _auth(**_YEAR)),
    ("ia_journal", _auth(**_YEAR, wh="01")),
    ("ia_journal", _auth(**_MONTH, date_from="2026-08-02", date_to="2026-08-01")),
    ("ia_journal", _auth(**_MONTH, date_from="2026-02-30")),
    ("ia_journal", _auth(**_MONTH, date_from="1000-01-01")),
    ("ia_journal", _auth(**_MONTH, vou_type="12345")),
    ("ia_journal", _auth(**_MONTH, batch="B1")),
    ("ia_ledger", _auth(**_MONTH)),
    ("ia_ledger", _auth(**_MONTH, inv="  ")),
    ("ia_ledger", _auth(**_MONTH, inv="9909001", limit=1001)),
    ("ia_ledger", _auth(**_MONTH, inv="9909001", date_from="2026-08-01")),
    ("ia_en_summary", _auth(period_from=1, period_to=1)),
    ("ia_en_summary", _auth(fiscal_year=2026, period_from=6, period_to=5)),
    ("ia_en_summary", _auth(fiscal_year=2026, period_from=0, period_to=5)),
    ("ia_en_summary", _auth(fiscal_year=2026, period_from=1, period_to=13)),
    ("ia_en_summary", _auth(**_MONTH, by_wh="no")),
    ("ia_en_summary", _auth(**_MONTH, customer="C" * 21)),
    ("ia_en_summary", _auth(**_MONTH, after="")),
)


def test_ia_models_leave_defaults_to_bridge() -> None:
    journal = IaJournalIn(**_LOGIN, **_MONTH)
    assert (journal.inv, journal.wh, journal.vou_type, journal.after, journal.limit) == (None,) * 5
    ledger = IaLedgerIn(**_LOGIN, **_YEAR, inv="9909001")
    assert (ledger.batch, ledger.limit, ledger.audit_ref()) == (None, None, "9909001")
    summary = IaEnSummaryIn(**_LOGIN, **_YEAR)
    assert (summary.by_wh, summary.by_customer, summary.nonzero, summary.limit) == (None,) * 4
    assert IaJournalIn(**_LOGIN, **_YEAR, inv="9909001").period_to == 12


@pytest.mark.parametrize("model", (IaJournalIn, IaLedgerIn, IaEnSummaryIn))
@pytest.mark.parametrize(
    "missing",
    ("fiscal_year", "period_from", "period_to"),
)
def test_ia_models_require_periods(model, missing: str) -> None:
    body = dict(_LOGIN, **_MONTH, inv="9909001")
    del body[missing]
    with pytest.raises(ValidationError):
        model(**body)


def test_ia_journal_wide_query_has_hint() -> None:
    with pytest.raises(ValidationError, match="请指定 inv"):
        IaJournalIn(**_LOGIN, **_YEAR)


def test_ia_outputs_keep_bridge_fields() -> None:
    journal = IaJournalOut(ok=True, items=[{"line_id": 1}], totals={"count": 1}, next=None, extra_field=1)
    assert journal.model_dump()["extra_field"] == 1
    ledger = IaLedgerOut(ok=True, opening={"qty": 1, "amt": 2}, closing=None, next="YWJj")
    assert ledger.closing is None and ledger.next == "YWJj"
    summary = IaEnSummaryOut(ok=True, items=[], sale_costing="销售出库单")
    assert summary.items == [] and summary.sale_costing == "销售出库单"


@pytest.mark.parametrize(("path", "bridge", "body", "keys"), _FORWARD)
def test_ia_reports_forward_exact_sealed_keys(path: str, bridge: str, body: dict, keys: set[str]) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(path, json=body)
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co" + bridge
    assert set(sent) == keys
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize(("name", "body"), _REJECTS)
def test_ia_reports_invalid_body_does_not_call(name: str, body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_R + name, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


@pytest.mark.parametrize("name", _NAMES)
def test_ia_reports_are_read_only_and_gated(name: str) -> None:
    assert ACCESS[f"co:reports/{name}"] == READ
    body = _auth(**_MONTH, inv="9909001")
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_R + name, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_R + name, json=body).status_code == 403
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_R + name, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/" + name


@pytest.mark.parametrize(
    ("name", "operation_id", "summary"),
    (
        ("ia_journal", "coReportIaJournal", "查询存货流水账"),
        ("ia_ledger", "coReportIaLedger", "查询存货明细账"),
        ("ia_en_summary", "coReportIaEnSummary", "汇总发出商品账"),
    ),
)
def test_ia_reports_openapi(name: str, operation_id: str, summary: str) -> None:
    operation = _spec()["paths"][_R + name]["post"]
    assert operation["summary"] == summary
    assert operation["operationId"] == operation_id
    assert operation["tags"] == ["报表"]
    assert "权限：只读" in operation["description"]
