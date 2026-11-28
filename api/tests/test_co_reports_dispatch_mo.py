"""发货单开票收款勾对 /v1/co/reports/dispatch_match 和生产订单明细 /v1/co/reports/mo_lines：
模型校验（缺省、上限、366 天、枚举、必填、未知字段）、转发的字段、提前拒绝、响应字段原样返回、权限。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_mfg import MO_LINES_DOC, MO_LINES_SUMMARY, MoLinesIn, MoLinesOut
from u8co_api.co_models_reports_sa import (
    DISPATCH_MATCH_DOC,
    DISPATCH_MATCH_SUMMARY,
    DispatchMatchIn,
    DispatchMatchOut,
)

_R = "/v1/co/reports/"
_NAMES = ("dispatch_match", "mo_lines")
_LOGIN = {"acc": "801", "operator": "op001", "password": "x"}
_FROM = {"date_from": "2026-09-01"}


def _model(cls, **extra):
    return cls(**_LOGIN, **extra)


def _fwd(name: str, body: dict, *keys: str) -> tuple:
    return (_R + name, "/v1/reports/" + name, body, _sealed(*keys))


_FORWARD = (
    _fwd("dispatch_match", _auth(**_FROM), "date_from"),
    _fwd(
        "dispatch_match",
        _auth(date_to="2026-09-30", partner="C900001", inv=["9909001"], include_unverified=True, include_closed=False,
              open_only=True, invoice_date_from="2026-09-01", invoice_date_to="2026-10-31", after="abc", limit=1000,
              **_FROM),
        "date_from", "date_to", "partner", "inv", "include_unverified", "include_closed", "open_only",
        "invoice_date_from", "invoice_date_to", "after", "limit",
    ),
    _fwd("mo_lines", _auth(**_FROM), "date_from"),
    _fwd(
        "mo_lines",
        _auth(date_to="2026-09-30", date_field="start", inv=["9909001"], mo_code="MO0001", dept="D901",
              status=["open", "closed"], include_issued=True, after="abc", limit=1, **_FROM),
        "date_from", "date_to", "date_field", "inv", "mo_code", "dept", "status", "include_issued", "after", "limit",
    ),
)

_REJECTS = tuple(
    (_R + name, _auth(**body))
    for name, body in (
        ("dispatch_match", {}),
        ("dispatch_match", {"date_from": "2026-9-1"}),
        ("dispatch_match", dict(_FROM, date_to="2026-08-31")),
        ("dispatch_match", dict(_FROM, date_to="2027-09-02")),
        ("dispatch_match", dict(_FROM, partner=" ")),
        ("dispatch_match", dict(_FROM, inv=["9909001"] * 21)),
        ("dispatch_match", dict(_FROM, open_only=1)),
        ("dispatch_match", dict(_FROM, invoice_date_from="2026-09-02", invoice_date_to="2026-09-01")),
        ("dispatch_match", dict(_FROM, limit=1001)),
        ("dispatch_match", dict(_FROM, status=["open"])),
        ("mo_lines", {}),
        ("mo_lines", dict(_FROM, date_to="2027-09-02")),
        ("mo_lines", dict(_FROM, date_field="due")),
        ("mo_lines", dict(_FROM, status=[])),
        ("mo_lines", dict(_FROM, status=["locked"])),
        ("mo_lines", dict(_FROM, status="open")),
        ("mo_lines", dict(_FROM, mo_code="a\tb")),
        ("mo_lines", dict(_FROM, include_issued="true")),
        ("mo_lines", dict(_FROM, limit=0)),
        ("mo_lines", dict(_FROM, open_only=True)),
    )
)


@pytest.mark.parametrize("cls", (DispatchMatchIn, MoLinesIn))
def test_defaults_are_left_to_the_bridge(cls) -> None:
    dumped = _model(cls, **_FROM).model_dump(exclude_none=True)
    assert dumped["date_from"] == "2026-09-01"
    assert not {"date_to", "inv", "after", "limit"} & set(dumped)


@pytest.mark.parametrize("cls", (DispatchMatchIn, MoLinesIn))
def test_span_is_at_most_366_days(cls) -> None:
    assert _model(cls, date_to="2027-09-01", **_FROM)
    with pytest.raises(ValidationError):
        _model(cls, date_to="2027-09-02", **_FROM)
    assert _model(cls, date_from="2024-01-01", date_to="2024-12-31")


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
    row = {"id": 1, "line_id": 2, "shipped_qty": 1.5, "x": 1}
    match = DispatchMatchOut(ok=True, items=[row], totals={"count": 1}, next=None, y=2)
    assert match.model_dump()["y"] == 2
    assert match.items[0]["x"] == 1
    assert match.totals["count"] == 1
    lines = MoLinesOut(ok=True, items=[{"status": "open", "x": 1}], next="abc", date_field="create")
    assert lines.items[0]["x"] == 1
    assert lines.next == "abc"


def test_texts_are_chinese_and_name_the_source() -> None:
    for summary, doc in ((DISPATCH_MATCH_SUMMARY, DISPATCH_MATCH_DOC), (MO_LINES_SUMMARY, MO_LINES_DOC)):
        assert summary
        assert "**用法**" in doc
        assert "**规则**" in doc
        assert "只查数据库，不调用 U8 组件" in doc


@pytest.mark.parametrize("name", _NAMES)
def test_reports_are_read_only_and_gated(name: str) -> None:
    assert ACCESS["co:reports/" + name] == READ
    body = _auth(**_FROM)
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(_R + name, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_R + name, json=body).status_code == 403
    outside = _client(fake).post(_R + name, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(_R + name, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == "/v1/reports/" + name
