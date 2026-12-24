"""复合写入 POST /v1/co/transactions：形状校验、逐步骤闸门 AND、审计与 OpenAPI，及共享路径对旧路由零影响。"""

from __future__ import annotations

import json

import pytest
from tests.compose_support import _CREATE_SO, _URL, _VERIFY_SO, _denied_line, _policy_client, _req
from tests.support import audit_line as _audit_line
from tests.test_co_gate import FakeBridge, _client, _login
from tests.test_co_update_close_gen import _spec
from u8co_api.readonly_exceptions import parse_exceptions

# ---- 1. 形状校验 ----


def test_shape_rejects_empty_and_over_20_steps() -> None:
    fake = FakeBridge()
    client = _client(fake)
    assert client.post(_URL, json=_req([])).status_code == 400
    assert client.post(_URL, json=_req([_VERIFY_SO] * 21)).status_code == 400
    assert fake.calls == []


@pytest.mark.parametrize(
    "bad_path",
    ["transactions", "vouchers/load", "/v1/co/vouchers/create", "no/such/route", "intercompany/generate_buyer"],
)
def test_shape_rejects_non_write_or_nested_step_path(bad_path: str) -> None:
    fake = FakeBridge()
    res = _client(fake).post(_URL, json=_req([_CREATE_SO, {"path": bad_path, "body": {}}]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "bad_request"
    assert err["step"] == 1
    assert err["path"] == bad_path
    assert fake.calls == []


def test_shape_rejects_duplicate_or_invalid_as() -> None:
    fake = FakeBridge()
    client = _client(fake)
    dup = client.post(_URL, json=_req([_CREATE_SO, {**_VERIFY_SO, "as": "so"}]))
    assert dup.status_code == 400
    assert dup.json()["error"]["step"] == 1
    assert dup.json()["error"]["path"] == "vouchers/verify"
    bad_as = client.post(_URL, json=_req([_CREATE_SO, {**_VERIFY_SO, "as": "BadName"}]))
    assert bad_as.status_code == 400
    bad_err = bad_as.json()["error"]
    assert bad_err["step"] == 1
    assert bad_err["path"] == "vouchers/verify"
    assert bad_err["field"] == "steps.1.as"
    assert fake.calls == []


@pytest.mark.parametrize(
    "bad_key",
    ["acc", "year", "operator", "date", "password", "password_enc", "dry_run", "idempotency_key", "caller", "caller_trust"],
)
def test_shape_rejects_envelope_or_dry_run_in_step_body(bad_key: str) -> None:
    fake = FakeBridge()
    bad_step = {"path": "vouchers/verify", "body": {"type": "sale_order", "action": "verify", "id": 1, bad_key: "x"}}
    res = _client(fake).post(_URL, json=_req([_CREATE_SO, bad_step]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "bad_request"
    assert err["step"] == 1
    assert err["path"] == "vouchers/verify"
    assert "第 2 步" in err["message"]
    assert fake.calls == []


@pytest.mark.parametrize("field", ["type", "action", "archive", "flag", "kind", "source_type"])
def test_shape_rejects_ref_in_classification_fields(field: str) -> None:
    fake = FakeBridge()
    bad_step = {"path": "vouchers/verify", "body": {field: {"$ref": "so.type"}}}
    res = _client(fake).post(_URL, json=_req([_CREATE_SO, bad_step]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "bad_request"
    assert err["step"] == 1
    assert fake.calls == []


def test_fields_and_compact_query_params_refused_on_transactions() -> None:
    fake = FakeBridge()
    client = _client(fake)
    r_fields = client.post(f"{_URL}?fields=ok", json=_req([_CREATE_SO]))
    assert r_fields.status_code == 400
    assert r_fields.json()["error"]["field"] == "fields"
    r_compact = client.post(f"{_URL}?compact=true", json=_req([_CREATE_SO]))
    assert r_compact.status_code == 400
    assert r_compact.json()["error"]["field"] == "compact"
    assert fake.calls == []


def test_invalid_step_path_is_not_echoed_unchecked() -> None:
    fake = FakeBridge()
    bad = {"path": "bad\npath!", "body": {}}
    res = _client(fake).post(_URL, json=_req([bad]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["step"] == 0
    assert "path" not in err
    assert "\n" not in err["message"]
    assert fake.calls == []


# ---- 2. 逐步骤闸门 AND ----


def test_read_only_account_is_and_across_steps(capsys) -> None:
    # 只放行 vouchers/create sale_order，不放行 vouchers/verify sale_order → 整笔 403，指向第 1 步。
    only_create = parse_exceptions(
        json.dumps([{"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]}]),
        ("803",),
    )
    fake = FakeBridge()
    client = _client(fake, read_only_accounts=("803",), read_only_exceptions=only_create)
    denied = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert denied.status_code == 403, denied.text
    err = denied.json()["error"]
    assert err["code"] == "account_read_only"
    assert err["step"] == 1
    assert err["path"] == "vouchers/verify"
    assert fake.calls == []
    line = _denied_line(capsys.readouterr().out, _URL)
    assert line["read_only_exception"] is False
    assert line["outcome"] == "account_read_only"

    # 两步都命中例外 → 放行并记 read_only_exception。
    both = parse_exceptions(
        json.dumps(
            [
                {"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]},
                {"type": "vouchers", "op": "verify", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]},
            ]
        ),
        ("803",),
    )
    fake2 = FakeBridge()
    client2 = _client(fake2, read_only_accounts=("803",), read_only_exceptions=both)
    ok = client2.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert ok.status_code == 200, ok.text
    assert len(fake2.calls) == 1
    line2 = _audit_line(capsys.readouterr().out, _URL)
    assert line2["read_only_exception"] is True
    assert line2["outcome"] == "read_only_exception"


def test_write_policy_refusal_on_second_step_blocks_whole_request(tmp_path) -> None:
    policy = {
        "version": 1,
        "unlisted": "deny",
        "accounts": {"803": {"allow": [{"type": "sale_order", "ops": ["create"]}]}},
    }
    client, fake = _policy_client(tmp_path, policy)
    denied = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert denied.status_code == 403, denied.text
    err = denied.json()["error"]
    assert err["code"] == "write_not_allowed"
    assert err["step"] == 1
    assert err["path"] == "vouchers/verify"
    assert err["detail"] == {"type": "sale_order", "op": "verify"}
    assert fake.calls == []


def test_write_policy_check_month_and_implied_run_per_step(tmp_path) -> None:
    # 1) sameMonth 跨月拒绝在第 1 步。
    policy = {
        "version": 1,
        "unlisted": "allow",
        "sameMonth": {"rules": [{"acc": "803", "type": "sale_order", "op": "create", "mode": "block"}]},
    }
    client, fake = _policy_client(tmp_path, policy)
    cross_step = {
        "path": "vouchers/create",
        "body": {"type": "sale_order", "head": {"dDate": "2026-08-01"}, "lines": [{"cInvCode": "I0001"}]},
    }
    denied = client.post(_URL, json=_req([_CREATE_SO, cross_step], date="2026-09-27"))
    assert denied.status_code == 409, denied.text
    err = denied.json()["error"]
    assert err["code"] == "cross_month"
    assert err["step"] == 1
    assert err["path"] == "vouchers/create"
    assert fake.calls == []

    # 2) write_implied：sale_out update 带 reverify，只放行 update 不放行 unverify → 拒绝。
    implied_policy = {
        "version": 1,
        "unlisted": "deny",
        "accounts": {"803": {"allow": [{"type": "sale_out", "ops": ["update"]}]}},
    }
    client2, fake2 = _policy_client(tmp_path, implied_policy)
    joint_step = {
        "path": "vouchers/update",
        "body": {"type": "sale_out", "id": 10, "reverify": True, "head": {"cMemo": "x"}},
    }
    denied2 = client2.post(_URL, json=_req([joint_step]))
    assert denied2.status_code == 403, denied2.text
    err2 = denied2.json()["error"]
    assert err2["code"] == "write_not_allowed"
    assert err2["step"] == 0
    assert err2["path"] == "vouchers/update"
    assert fake2.calls == []


def test_may_call_runs_per_step(monkeypatch) -> None:
    from u8co_api import co_compose

    real_may_call = co_compose.may_call
    seen: list[str] = []

    def _deny_verify(write, read, action, mgmt=False, perm_evaluate=False):
        seen.append(action)
        if action == "co:vouchers/verify":
            return False
        return real_may_call(write, read, action, mgmt, perm_evaluate)

    monkeypatch.setattr(co_compose, "may_call", _deny_verify)
    fake = FakeBridge()
    denied = _client(fake).post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert denied.status_code == 403, denied.text
    err = denied.json()["error"]
    assert err["step"] == 1
    assert err["path"] == "vouchers/verify"
    assert seen == ["co:vouchers/create", "co:vouchers/verify"]
    assert fake.calls == []


# ---- 3. 审计与共享路径对旧路由零影响 ----


def test_audit_records_compose_and_steps_while_existing_write_is_unchanged(tmp_path, capsys) -> None:
    policy = {
        "version": 1,
        "unlisted": "deny",
        "accounts": {"803": {"allow": [{"type": "sale_order", "ops": ["create", "verify"]}]}},
    }
    client, fake = _policy_client(tmp_path, policy)
    ok = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert ok.status_code == 200, ok.text
    cmp_line = _audit_line(capsys.readouterr().out, _URL)
    assert cmp_line["type"] == "compose"
    assert cmp_line["op"] == "compose"
    assert cmp_line["steps"] == [
        {"action": "co:vouchers/create", "type": "sale_order", "op": "create"},
        {"action": "co:vouchers/verify", "type": "sale_order", "op": "verify"},
    ]

    # 旧写路由走同一套共享路径（check_write_policy、attach_caller、calllog）：响应、桥请求体与审计行与以前完全一致。
    standalone = client.post(
        "/v1/co/vouchers/create",
        json=_login(type="sale_order", head={"cCusCode": "C900001"}, lines=[{"cInvCode": "I0001"}]),
    )
    assert standalone.status_code == 200, standalone.text
    assert fake.calls[-1][0] == "/v1/vouchers/create"
    assert fake.calls[-1][1]["caller"] == "tool:tool-a"
    assert fake.calls[-1][1]["caller_trust"] == "tool"
    old_line = _audit_line(capsys.readouterr().out, "/v1/co/vouchers/create")
    assert old_line["type"] == "sale_order"
    assert old_line["op"] == "create"
    assert "steps" not in old_line


def test_openapi_documents_transactions_and_error_fields() -> None:
    spec = _spec()
    op = spec["paths"][_URL]["post"]
    assert op["x-u8co-access"] == "write"
    assert "x-u8co-dry-run" not in op
    schema_200 = op["responses"]["200"]["content"]["application/json"]["schema"]
    assert schema_200.get("$ref") == "#/components/schemas/CoComposeOut"
    assert any(p.get("name") == "Idempotency-Key" for p in op.get("parameters", []))
    assert "$ref 路径对应前步单独调用时的响应字段" in op["description"]
    err_props = spec["components"]["schemas"]["ErrorDetail"]["properties"]
    assert {"step", "path", "rolled_back", "warnings"} <= set(err_props)
