"""待制单清单 /v1/co/reports/arap_pending_vouchers、系统选项 /v1/co/reports/options：模型校验（缺省、上限、必填、
不分页、未知字段）、转发的字段、提前拒绝、响应原样返回（含口令类选项的遮蔽标记）、权限和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _SECRET, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_models_reports_work import (
    OPTIONS_DOC,
    PENDING_DOC,
    ArapPendingVouchersIn,
    ArapPendingVouchersOut,
    OptionsIn,
    OptionsOut,
)

_PENDING = "/v1/co/reports/arap_pending_vouchers"
_OPTIONS = "/v1/co/reports/options"
_LOGIN = {"acc": "801", "operator": "op001", "password": "pw"}
_NAMES = [f"n{i}" for i in range(201)]

_FORWARD = (
    (_PENDING, _auth(flag="AR"), _sealed("flag")),
    (
        _PENDING,
        _auth(
            flag="AP",
            date_from="2026-01-01",
            date_to="2026-12-31",
            kind="process",
            partner="C900001",
            limit=200,
            after="abc_-",
        ),
        _sealed("flag", "date_from", "date_to", "kind", "partner", "limit", "after"),
    ),
    (_OPTIONS, _auth(), _sealed()),
    (
        _OPTIONS,
        _auth(sys_id="AR", names=["bXJLL"], fiscal_year=2026),
        _sealed("sys_id", "names", "fiscal_year"),
    ),
)

_REJECTS = (
    (_PENDING, _auth()),
    (_PENDING, _auth(flag="ar")),
    (_PENDING, _auth(flag="AR", kind="9P")),
    (_PENDING, _auth(flag="AR", limit=0)),
    (_PENDING, _auth(flag="AR", limit=201)),
    (_PENDING, _auth(flag="AR", limit="5")),
    (_PENDING, _auth(flag="AR", partner="  ")),
    (_PENDING, _auth(flag="AR", date_from="2026-02-30")),
    (_PENDING, _auth(flag="AR", date_from="2026-03-02", date_to="2026-03-01")),
    (_PENDING, _auth(flag="AR", date_from="2025-01-01", date_to="2026-01-02")),
    (_PENDING, _auth(flag="AR", date_to="2100-01-01")),
    (_PENDING, _auth(flag="AR", fiscal_year=2026)),
    (_OPTIONS, _auth(sys_id="MO")),
    (_OPTIONS, _auth(sys_id="gl")),
    (_OPTIONS, _auth(names=[])),
    (_OPTIONS, _auth(names=_NAMES)),
    (_OPTIONS, _auth(names="bXJLL")),
    (_OPTIONS, _auth(names=["  "])),
    (_OPTIONS, _auth(fiscal_year=1999)),
    (_OPTIONS, _auth(after="x")),
    (_OPTIONS, _auth(limit=10)),
)


def test_pending_in_defaults_and_values() -> None:
    minimal = ArapPendingVouchersIn(**_LOGIN, flag="AR")
    assert (minimal.date_from, minimal.date_to, minimal.kind, minimal.partner) == (None, None, None, None)
    assert (minimal.after, minimal.limit) == (None, None)
    leap = ArapPendingVouchersIn(**_LOGIN, flag="AP", date_from="2024-01-01", date_to="2024-12-31", limit=1)
    assert (leap.date_from, leap.date_to, leap.limit) == ("2024-01-01", "2024-12-31", 1)
    assert ArapPendingVouchersIn(**_LOGIN, flag="AR", date_from="2020-01-01").date_to is None


def test_options_in_defaults_and_values() -> None:
    minimal = OptionsIn(**_LOGIN)
    assert (minimal.sys_id, minimal.names, minimal.fiscal_year) == (None, None, None)
    full = OptionsIn(**_LOGIN, sys_id="CA", names=_NAMES[:200], fiscal_year=2026)
    assert (full.sys_id, len(full.names), full.fiscal_year) == ("CA", 200, 2026)


@pytest.mark.parametrize("extra", ({"after": "x"}, {"limit": 1}, {"unknown": 1}))
def test_options_in_has_no_paging(extra: dict) -> None:
    with pytest.raises(ValidationError):
        OptionsIn(**_LOGIN, **extra)


@pytest.mark.parametrize(("path", "body", "keys"), _FORWARD)
def test_work_reports_forward_exact_sealed_keys(path: str, body: dict, keys: set[str]) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(path, json=body)
        assert response.status_code == 200, response.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert method == "POST"
    assert seen == "/u8co" + path.replace("/v1/co", "/v1")
    assert set(sent) == keys
    assert _SECRET.encode() not in raw


@pytest.mark.parametrize(("path", "body"), _REJECTS)
def test_work_reports_invalid_body_does_not_call(path: str, body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(path, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_out_models_keep_bridge_fields() -> None:
    pending = ArapPendingVouchersOut(ok=True, flag="AR", counts={"bill": 0}, items=[], extra_field=1)
    assert pending.model_dump()["extra_field"] == 1
    assert pending.model_dump()["next"] is None
    options = OptionsOut(ok=True, sys_id="GL", fiscal_year=None, items=[{"name": "bXJLL", "value": "True"}])
    assert options.model_dump()["items"][0]["value"] == "True"


class _WorkBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        if path.endswith("/options"):
            plain = {"name": "bXJLL", "id": "64", "caption": "现金流量必须录项目", "type": "Boolean"}
            plain.update({"value": "True", "default": "True", "visible": True, "enabled": True})
            secret = {"name": "cAccArchiveFtpPwd", "id": "70", "caption": "口令", "type": "String"}
            secret.update({"value": None, "default": None, "visible": True, "enabled": True, "redacted": True})
            return {"ok": True, "sys_id": "GL", "fiscal_year": None, "items": [plain, secret]}
        item = {"class": "bill", "vouch_type": "26", "proc_style": None, "kind": "sale_invoice", "id": 12}
        item.update({"cancel_no": None, "code": "SI0001", "partner": "C900001", "reg_date": "2026-09-01"})
        item.update({"period": 9, "amount": 100.5, "voucherable": True, "route": "arap/voucher", "reason": None})
        return {"ok": True, "flag": "AR", "items": [item], "counts": {"bill": 1}, "next": None}


def test_pending_response_keeps_bridge_fields() -> None:
    body = _client(_WorkBridge()).post(_PENDING, json=_auth(flag="AR", kind="bill")).json()
    assert body["counts"] == {"bill": 1}
    item = body["items"][0]
    assert (item["kind"], item["id"], item["route"], item["voucherable"]) == ("sale_invoice", 12, "arap/voucher", True)
    assert item["cancel_no"] is None and item["amount"] == 100.5


def test_options_response_keeps_redaction() -> None:
    items = _client(_WorkBridge()).post(_OPTIONS, json=_auth()).json()["items"]
    assert items[0]["value"] == "True"
    assert "redacted" not in items[0]
    assert (items[1]["value"], items[1]["default"], items[1]["redacted"]) == (None, None, True)


def test_options_response_passes_writeoff_by_line() -> None:
    class _ByLine(_WorkBridge):
        def call(self, path: str, payload: dict) -> dict:
            got = super().call(path, payload)
            return dict(got, sys_id="AR", writeoff_by_line=True)

    body = _client(_ByLine()).post(_OPTIONS, json=_auth(sys_id="AR")).json()
    assert body["writeoff_by_line"] is True
    assert OptionsOut(ok=True, sys_id="GL").model_dump()["writeoff_by_line"] is None


def test_docs_state_the_rules() -> None:
    assert "核销批次" in PENDING_DOC and len(PENDING_DOC) <= 200
    assert "口令" in OPTIONS_DOC and len(OPTIONS_DOC) <= 200
    assert "366" in ArapPendingVouchersIn.model_fields["date_from"].description


@pytest.mark.parametrize(
    ("path", "body"),
    ((_PENDING, _auth(flag="AP")), (_OPTIONS, _auth(sys_id="GL"))),
)
def test_work_reports_are_read_only_and_gated(path: str, body: dict) -> None:
    assert ACCESS["co:" + path.removeprefix("/v1/co/")] == READ
    fake = FakeBridge()
    assert _client(fake, co_enabled=False).post(path, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(path, json=body).status_code == 403
    outside = _client(fake).post(path, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _client(fake, claims=base_claims(u8co_read=True)).post(path, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == path.replace("/v1/co", "/v1")


@pytest.mark.parametrize(
    ("path", "summary", "operation_id", "model", "fields"),
    (
        (
            _PENDING,
            "列出待制单清单",
            "coReportArapPendingVouchers",
            "ArapPendingVouchersIn",
            {"flag", "date_from", "date_to", "kind", "partner", "after", "limit"},
        ),
        (_OPTIONS, "读取系统选项", "coReportOptions", "OptionsIn", {"sys_id", "names", "fiscal_year"}),
    ),
)
def test_work_reports_openapi(path: str, summary: str, operation_id: str, model: str, fields: set[str]) -> None:
    spec = _spec()
    operation = spec["paths"][path]["post"]
    assert operation["summary"] == summary
    assert operation["operationId"] == operation_id
    assert operation["tags"] == ["报表"]
    assert "权限：只读" in operation["description"]
    assert fields <= set(spec["components"]["schemas"][model]["properties"])
