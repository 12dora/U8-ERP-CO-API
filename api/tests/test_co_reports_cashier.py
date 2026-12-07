"""出纳账 /v1/co/reports/bank_diary、cash_diary、funds_daily：模型校验、转发的字段、提前拒绝、响应字段原样返回、
权限和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_cashier import (
    BANK_DIARY_DOC,
    CASH_DIARY_DOC,
    FUNDS_DAILY_DOC,
    BankDiaryIn,
    CashDiaryIn,
    CashDiaryOut,
    FundsDailyIn,
    FundsDailyOut,
)

_R = "/v1/co/reports/"
_LOGIN = {"acc": "801", "operator": "op001", "password": "pw"}
_RANGE = {"code": "801", "period_from": 8, "period_to": 8}
_DIARIES = ("bank_diary", "cash_diary")
_DIARY_ALL = {
    "code": "801",
    "include_sub": False,
    "fiscal_year": 2026,
    "date_from": "2026-09-05",
    "date_to": "2026-09-20",
    "include_unposted": True,
    "cashier_signed_only": True,
    "include_adjust": True,
    "after": "opaque",
    "limit": 1000,
}
_FUNDS_ALL = {"include_unposted": True, "kind": "bank", "grade_from": 1, "grade_to": 2, "activity": "nonzero"}


def _forwards() -> tuple:
    rows = [("funds_daily", _auth(), _sealed()), ("funds_daily", _auth(**_FUNDS_ALL), _sealed(*_FUNDS_ALL))]
    for name in _DIARIES:
        rows.append((name, _auth(**_RANGE), _sealed(*_RANGE)))
        rows.append((name, _auth(**_DIARY_ALL), _sealed(*_DIARY_ALL)))
    return tuple(rows)


def _rejects() -> tuple:
    diary = (
        {"period_from": 8, "period_to": 8},
        {"code": "801"},
        {"code": "80%", "period_from": 8, "period_to": 8},
        {"code": "801", "period_from": 8},
        {"code": "801", "period_from": 9, "period_to": 8},
        {"code": "801", "period_from": 8, "period_to": 13},
        {"code": "801", "date_from": "2026-09-05"},
        {"code": "801", "date_from": "2026-09-05", "date_to": "2026-09-04"},
        {"code": "801", "date_from": "2025-12-31", "date_to": "2026-01-01"},
        dict(_RANGE, date_from="2026-09-05"),
        dict(_RANGE, limit=1001),
        dict(_RANGE, include_adjust="true"),
        dict(_RANGE, cashier_signed_only=1),
        dict(_RANGE, customer="C900001"),
    )
    funds = (
        {"kind": "all"},
        {"activity": "any"},
        {"grade_from": 0},
        {"grade_to": 10},
        {"grade_from": 3, "grade_to": 2},
        {"include_unposted": "yes"},
        {"date": "2026-02-30"},
        {"after": "x"},
        {"code": "801"},
    )
    rows = [(name, _auth(**extra)) for name in _DIARIES for extra in diary]
    return tuple(rows + [("funds_daily", _auth(**extra)) for extra in funds])


def test_diary_in_defaults() -> None:
    minimal = BankDiaryIn(**_LOGIN, **_RANGE)
    assert (minimal.include_sub, minimal.include_unposted, minimal.limit, minimal.after) == (None,) * 4
    assert CashDiaryIn(**_LOGIN, **_DIARY_ALL).limit == 1000
    assert minimal.audit_ref() == "801"


def test_funds_in_requires_date() -> None:
    with pytest.raises(ValidationError):
        FundsDailyIn(**_LOGIN)
    one = FundsDailyIn(**_LOGIN, date="2026-09-27")
    assert (one.kind, one.activity, one.grade_from, one.grade_to) == (None,) * 4
    assert one.audit_ref() == "2026-09-27"


@pytest.mark.parametrize(("name", "body", "keys"), _forwards())
def test_cashier_forwards_exact_sealed_keys(name: str, body: dict, keys: set[str]) -> None:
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


@pytest.mark.parametrize(("name", "body"), _rejects())
def test_cashier_invalid_body_does_not_call(name: str, body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_R + name, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_out_models_keep_bridge_fields() -> None:
    diary = CashDiaryOut(ok=True, line_count=0, accounts=[{"code": "802"}], items=[], extra_field=True).model_dump()
    assert diary["accounts"] == [{"code": "802"}]
    assert diary["next"] is None
    assert diary["extra_field"] is True
    funds = FundsDailyOut(ok=True, count=0, totals={"opening": 0}, items=[], extra_field=1).model_dump()
    assert funds["totals"] == {"opening": 0}
    assert funds["extra_field"] == 1


@pytest.mark.parametrize("name", (*_DIARIES, "funds_daily"))
def test_cashier_is_read_only_and_gated(name: str) -> None:
    assert ACCESS[f"co:reports/{name}"] == READ
    body = _auth() if name == "funds_daily" else _auth(**_RANGE)
    path = _R + name
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(path, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(path, json=body).status_code == 403
    outside = _client(fake).post(path, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(path, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == f"/v1/reports/{name}"


def test_cashier_openapi_and_docs() -> None:
    spec = _spec()
    for name, title, operation_id in (
        ("bank_diary", "银行日记账", "coReportBankDiary"),
        ("cash_diary", "现金日记账", "coReportCashDiary"),
        ("funds_daily", "资金日报", "coReportFundsDaily"),
    ):
        operation = spec["paths"][_R + name]["post"]
        assert operation["summary"] == title
        assert operation["operationId"] == operation_id
        assert operation["tags"] == ["报表"]
        assert "权限：只读" in operation["description"]
    assert "date" in spec["components"]["schemas"]["FundsDailyIn"]["required"]
    assert "GL040301" in BANK_DIARY_DOC  # 功能权限留在说明里
    assert "GL040101" in CASH_DIARY_DOC
    assert "GL040501" in FUNDS_DAILY_DOC
