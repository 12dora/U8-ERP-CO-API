"""复合写入补充测试（C2F）：无 $ref 步骤模型校验、审计完整性与只读例外顺序/混合命中、
连带写入、with_arap_verify 双重命中、幂等键跳过跨月与字段前缀。"""

from __future__ import annotations

import json
from datetime import datetime

from tests.compose_support import _CREATE_SO, _URL, _VERIFY_SO, _denied_line, _policy_client, _req
from tests.support import audit_line as _audit_line
from tests.test_co_gate import FakeBridge, _client
from u8co_api.readonly_exceptions import parse_exceptions

# ---- 1. 无 $ref 步骤走单路由模型校验与规范化 ----


def test_ref_free_step_validates_with_route_model_and_prefixes_field() -> None:
    fake = FakeBridge()
    client = _client(fake)
    # with_arap_verify=true 但外层未预演：单路由模型拒绝，重标 step/path 与 steps.0.body. 前缀。
    bad_pre = {
        "path": "arap/voucher",
        "body": {"flag": "AR", "type": "sale_invoice", "id": 1, "with_arap_verify": True},
    }
    res = client.post(_URL, json=_req([bad_pre]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "bad_request"
    assert err["step"] == 0
    assert err["path"] == "arap/voucher"
    assert err["field"].startswith("steps.0.body.")
    assert fake.calls == []

    # 未知字段（extra="forbid"）在无 $ref 步骤上同样被单路由模型拒绝。
    extra = {
        "path": "vouchers/create",
        "body": {**_CREATE_SO["body"], "unknown_extra_key": 1},
    }
    res2 = client.post(_URL, json=_req([_CREATE_SO, extra]))
    assert res2.status_code == 400, res2.text
    err2 = res2.json()["error"]
    assert err2["step"] == 1
    assert err2["path"] == "vouchers/create"
    assert err2["field"] == "steps.1.body.unknown_extra_key"
    assert fake.calls == []


def test_ref_free_arap_voucher_ids_fills_type_for_gate_and_forwarding() -> None:
    exc = parse_exceptions(
        json.dumps([{"type": "arap", "op": "voucher", "voucher": "sale_invoice", "accounts": ["803"], "operators": ["op001"]}]),
        ("803",),
    )
    fake = FakeBridge()
    client = _client(fake, read_only_accounts=("803",), read_only_exceptions=exc)
    step = {"path": "arap/voucher", "body": {"flag": "AR", "ids": [{"type": "sale_invoice", "id": 12}, {"type": "sale_invoice", "id": 13}]}}
    ok = client.post(_URL, json=_req([step]))
    assert ok.status_code == 200, ok.text
    forwarded_body = fake.calls[0][1]["steps"][0]["body"]
    assert forwarded_body["type"] == "sale_invoice"
    assert "acc" not in forwarded_body and "dry_run" not in forwarded_body
    # ids 带 $ref 的步骤不过单路由模型，顶层 type 同样补上。
    ids = [{"type": "sale_invoice", "id": {"$ref": "inv.id"}}, {"type": "sale_invoice", "id": 13}]
    ref = client.post(_URL, json=_req([{"path": "arap/voucher", "body": {"flag": "AR", "ids": ids}}]))
    assert ref.status_code == 200, ref.text
    assert fake.calls[1][1]["steps"][0]["body"] == {"flag": "AR", "ids": ids, "type": "sale_invoice"}


# ---- 2. 组合步骤的其余校验 ----


def test_audit_lists_all_attempted_steps_even_on_early_refusal(tmp_path, capsys) -> None:
    policy = {
        "version": 1,
        "unlisted": "deny",
        "accounts": {"803": {"allow": [{"type": "sale_order", "ops": ["verify"]}]}},
    }
    client, fake = _policy_client(tmp_path, policy)
    denied = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert denied.status_code == 403, denied.text
    assert fake.calls == []
    line = _denied_line(capsys.readouterr().out, _URL)
    assert line["steps"] == [
        {"action": "co:vouchers/create", "type": "sale_order", "op": "create"},
        {"action": "co:vouchers/verify", "type": "sale_order", "op": "verify"},
    ]


def test_read_only_account_policy_refusal_keeps_read_only_audit_flags(tmp_path, capsys) -> None:
    exc = parse_exceptions(
        json.dumps([{"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]}]),
        ("803",),
    )
    policy = {"version": 1, "unlisted": "deny", "accounts": {"803": {"allow": []}}}
    path = tmp_path / "write-policy.json"
    path.write_text(json.dumps(policy, ensure_ascii=False), encoding="utf-8")
    fake = FakeBridge()
    client = _client(fake, read_only_accounts=("803",), read_only_exceptions=exc, write_policy_file=str(path))
    from u8co_api.write_policy import WritePolicy

    client.app.state.write_policy = WritePolicy(str(path), now=lambda: datetime(2026, 10, 2, 10, 0))
    denied = client.post(_URL, json=_req([_CREATE_SO]))
    assert denied.status_code == 403, denied.text
    assert denied.json()["error"]["code"] == "write_not_allowed"
    assert fake.calls == []
    line = _denied_line(capsys.readouterr().out, _URL)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "operator"
    assert line["outcome"] == "write_not_allowed"
    assert line["steps"][0]["read_only_match"] == "operator"


def test_read_only_match_mixed_caller_and_operator_picks_first_and_logs_per_step(capsys) -> None:
    # 第 0 步命中 callers 行（caller），第 1 步命中 operators 行（operator）→ 顶层取首个非空命中 caller，每步各自记录。
    mixed = parse_exceptions(
        json.dumps(
            [
                {"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "callers": ["tool"]},
                {"type": "vouchers", "op": "verify", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]},
            ]
        ),
        ("803",),
    )
    fake = FakeBridge()
    client = _client(fake, read_only_accounts=("803",), read_only_exceptions=mixed)
    ok = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO]))
    assert ok.status_code == 200, ok.text
    line = _audit_line(capsys.readouterr().out, _URL)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    assert line["steps"][0]["read_only_match"] == "caller"
    assert line["steps"][1]["read_only_match"] == "operator"


def test_implied_and_read_only_joint_on_later_step(tmp_path) -> None:
    # 1) 只读例外：第 0 步放行，第 1 步 sale_out update 带 reverify，只放行 update 不放行 verify → 第 1 步 403。
    exc = parse_exceptions(
        json.dumps(
            [
                {"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]},
                {"type": "vouchers", "op": "update", "voucher": "sale_out", "accounts": ["803"], "operators": ["op001"]},
            ]
        ),
        ("803",),
    )
    joint_step = {
        "path": "vouchers/update",
        "body": {"type": "sale_out", "id": 10, "reverify": True, "head": {"cMemo": "x"}},
    }
    fake = FakeBridge()
    denied = _client(fake, read_only_accounts=("803",), read_only_exceptions=exc).post(_URL, json=_req([_CREATE_SO, joint_step]))
    assert denied.status_code == 403, denied.text
    err = denied.json()["error"]
    assert err["code"] == "account_read_only"
    assert err["step"] == 1
    assert err["path"] == "vouchers/update"
    assert fake.calls == []

    # 2) 写入策略：第 0 步放行，第 1 步连带 unverify 被拒 → 第 1 步 403。
    policy = {
        "version": 1,
        "unlisted": "deny",
        "accounts": {
            "803": {"allow": [{"type": "sale_order", "ops": ["create"]}, {"type": "sale_out", "ops": ["update"]}]}
        },
    }
    client2, fake2 = _policy_client(tmp_path, policy)
    denied2 = client2.post(_URL, json=_req([_CREATE_SO, joint_step]))
    assert denied2.status_code == 403, denied2.text
    err2 = denied2.json()["error"]
    assert err2["code"] == "write_not_allowed"
    assert err2["step"] == 1
    assert err2["path"] == "vouchers/update"
    assert fake2.calls == []


def test_with_arap_verify_dual_match_inside_composite_dry_and_non_dry() -> None:
    voucher_step = {
        "path": "arap/voucher",
        "body": {"flag": "AR", "type": "sale_invoice", "id": 10, "with_arap_verify": True},
    }
    only_voucher = parse_exceptions(
        json.dumps(
            [
                {"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]},
                {"type": "arap", "op": "voucher", "voucher": "sale_invoice", "accounts": ["803"], "operators": ["op001"]},
            ]
        ),
        ("803",),
    )
    both = parse_exceptions(
        json.dumps(
            [
                {"type": "vouchers", "op": "create", "voucher": "sale_order", "accounts": ["803"], "operators": ["op001"]},
                {"type": "arap", "op": "voucher", "voucher": "sale_invoice", "accounts": ["803"], "operators": ["op001"]},
                {"type": "vouchers", "op": "arap_verify", "voucher": "sale_invoice", "accounts": ["803"], "operators": ["op001"]},
            ]
        ),
        ("803",),
    )
    # 1) 预演但缺 vouchers/arap_verify 例外 → 403。
    fake1 = FakeBridge()
    d1 = _client(fake1, read_only_accounts=("803",), read_only_exceptions=only_voucher).post(
        _URL, json=_req([_CREATE_SO, voucher_step], dry_run=True)
    )
    assert d1.status_code == 403, d1.text
    assert d1.json()["error"]["step"] == 1
    assert fake1.calls == []

    # 2) 非预演（dry_run=false）：无 $ref 被单路由模型拒 400；含 $ref 时由只读例外拒 403。
    fake2 = FakeBridge()
    d2 = _client(fake2, read_only_accounts=("803",), read_only_exceptions=both).post(
        _URL, json=_req([_CREATE_SO, voucher_step], dry_run=False)
    )
    assert d2.status_code == 400, d2.text
    assert d2.json()["error"]["step"] == 1
    ref_voucher_step = {
        "path": "arap/voucher",
        "body": {"flag": "AR", "type": "sale_invoice", "id": {"$ref": "so.id"}, "with_arap_verify": True},
    }
    d2_ref = _client(fake2, read_only_accounts=("803",), read_only_exceptions=both).post(
        _URL, json=_req([_CREATE_SO, ref_voucher_step], dry_run=False)
    )
    assert d2_ref.status_code == 403, d2_ref.text
    assert d2_ref.json()["error"]["step"] == 1
    assert fake2.calls == []

    # 3) 预演且两条例外都在 → 200，dry_run="rollback"。
    fake3 = FakeBridge()
    ok = _client(fake3, read_only_accounts=("803",), read_only_exceptions=both).post(
        _URL, json=_req([_CREATE_SO, voucher_step], dry_run=True)
    )
    assert ok.status_code == 200, ok.text
    assert ok.json()["dry_run"] == "rollback"
    assert len(fake3.calls) == 1


def test_check_month_skipped_with_idempotency_key_and_field_prefixed_without(tmp_path) -> None:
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
    # 不带 Idempotency-Key → 409 cross_month（cross_month 不带 field，带 detail.doc_date）。
    denied = client.post(_URL, json=_req([_CREATE_SO, cross_step], date="2026-09-27"))
    assert denied.status_code == 409, denied.text
    err = denied.json()["error"]
    assert err["code"] == "cross_month"
    assert err["step"] == 1
    assert err["path"] == "vouchers/create"
    assert "field" not in err
    assert err["detail"]["doc_date"] == "2026-08-01"
    assert fake.calls == []

    # 非法表头日期 → 400 bad_request，field 固定带 steps.1.body. 前缀。
    bad_date_step = {
        "path": "vouchers/create",
        "body": {"type": "sale_order", "head": {"dDate": "not-a-date"}, "lines": [{"cInvCode": "I0001"}]},
    }
    bad_date = client.post(_URL, json=_req([_CREATE_SO, bad_date_step], date="2026-09-27"))
    assert bad_date.status_code == 400, bad_date.text
    bad_err = bad_date.json()["error"]
    assert bad_err["step"] == 1
    assert bad_err["path"] == "vouchers/create"
    assert bad_err["field"] == "steps.1.body.head.dDate"
    assert fake.calls == []

    # 带 Idempotency-Key → 逐步骤跳过 check_month（与单路由一致），放行到桥。
    ok = client.post(
        _URL,
        json=_req([_CREATE_SO, cross_step], date="2026-09-27"),
        headers={"Idempotency-Key": "cmp-cross-month-1"},
    )
    assert ok.status_code == 200, ok.text
    assert len(fake.calls) == 1


def test_write_policy_step_relative_field_is_prefixed(tmp_path) -> None:
    policy = {
        "version": 1,
        "unlisted": "allow",
        "defaults": {"maxLines": 1},
    }
    client, fake = _policy_client(tmp_path, policy)
    two_lines = {
        "path": "vouchers/create",
        "body": {
            "type": "sale_order",
            "head": {"cCusCode": "C900001"},
            "lines": [{"cInvCode": "I0001", "iQuantity": 1}, {"cInvCode": "I0002", "iQuantity": 2}],
        },
    }
    denied = client.post(_URL, json=_req([_CREATE_SO, two_lines]))
    assert denied.status_code == 400, denied.text
    err = denied.json()["error"]
    assert err["code"] == "write_limit"
    assert err["step"] == 1
    assert err["path"] == "vouchers/create"
    assert err["field"] == "steps.1.body.lines"
    assert fake.calls == []
