"""只读例外 type=arap、op=voucher_delete：开放发票取消制单 arap/voucher/delete（voucher 为 sale_invoice 或 purchase_invoice）。

按请求体 flag（须与 voucher 同侧：AR / AP）与顶层 type（须等于 voucher）比较；路径须恰为 arap/voucher/delete、
写入分类是 (arap, voucher_delete)；制单 voucher、重做 voucher_redo 规则不连带放行取消制单，取消制单规则也不连带放行它们。
带 with_arap_unverify: true 时，只读例外另须同时命中同单据类型的 vouchers/arap_unverify 规则（正式与预演均同判），
写入策略另须同时放行 (<type>, unverify)。与桥 ReadOnlyExceptionArapSelfTest / WriteClassSelfTest 同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json
from pathlib import Path

import pytest
from tests.support import audit_line, entry
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _client, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_arap_ops import DELETE_VOUCHERS, arap_kinds, arap_route
from u8co_api.readonly_exceptions import ReadOnlyException, allows, match_of, parse_exceptions
from u8co_api.write_policy import WritePolicy

_APP = "app-a"
_BASE = {"accounts": ["803"], "type": "arap", "op": "voucher_delete"}
_WHO = {"acc": "803", "operator": "op001"}
_SALE = "sale_invoice"
_PUR = "purchase_invoice"
_ACTION = "co:arap/voucher/delete"
_PATH = "/v1/co/arap/voucher/delete"
_PZ_AR = "AR0000000000012"
_PZ_AP = "AP0000000000012"


def _rule(voucher: str | None = _SALE, who: dict | None = None, **over) -> tuple:
    item = {**_BASE, **(who if who is not None else {"callers": [_APP]}), **over}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _unverify_rule(voucher: str = _SALE, who: dict | None = None, **over) -> tuple:
    item = {
        "accounts": ["803"],
        **(who if who is not None else {"callers": [_APP]}),
        "type": "vouchers",
        "op": "arap_unverify",
        "voucher": voucher,
        **over,
    }
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(flag: str = "AR", kind: str | None = _SALE, **extra) -> dict:
    body = {**_WHO, "flag": flag, "pz_id": flag + "0000000000012", **extra}
    if kind is not None:
        body["type"] = kind
    return body


# ---- 解析 ----


def test_registry_and_route() -> None:
    assert DELETE_VOUCHERS == (_SALE, _PUR)
    assert arap_kinds("voucher_delete") == (_SALE, _PUR)
    assert arap_route("voucher_delete") == _ACTION


@pytest.mark.parametrize("voucher", DELETE_VOUCHERS)
def test_caller_row_parses_and_summarises(voucher: str) -> None:
    (item,) = _rule(voucher)
    assert (item.type, item.op, item.voucher) == ("arap", "voucher_delete", voucher)
    assert item.summary() == {**_BASE, "callers": [_APP], "voucher": voucher}


def test_operator_row_parses() -> None:
    (item,) = _rule(_PUR, who={"operators": ["op009"]})
    assert item.summary() == {**_BASE, "operators": ["op009"], "voucher": _PUR}


@pytest.mark.parametrize("voucher", ("ar_receipt", "ap_payment", "SALE_INVOICE", "", None, 1))
def test_other_vouchers_stop_the_process(voucher) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "voucher": voucher}])
    _exits(raw, _RO, "voucher 在 type=arap 的 op=voucher_delete 时只能是")


def test_voucher_is_required() -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP]}]), _RO, "voucher 在 type=arap 时必须给出")


@pytest.mark.parametrize("op", ("voucher/delete", "delete", "Voucher_delete"))
def test_path_like_ops_stop_the_process(op: str) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "voucher": _SALE, "op": op}])
    _exits(raw, _RO, "op 在 type=arap 时只能是")


# ---- allows / match_of ----


def test_delete_is_allowed_for_sale_and_purchase_invoices() -> None:
    assert match_of(_rule(_SALE), _ACTION, _ask("AR", _SALE), _APP) == "caller"
    assert allows(_rule(_SALE), _ACTION, _ask("AR", _SALE, dry_run=True), _APP) is True
    assert allows(_rule(_SALE), _ACTION, _ask("AR", _SALE, with_arap_unverify=False), _APP) is True
    assert match_of(_rule(_PUR), _ACTION, _ask("AP", _PUR), _APP) == "caller"
    assert allows(_rule(_PUR), _ACTION, _ask("AP", _PUR, dry_run=True), _APP) is True


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rule(_SALE, who={"operators": ["op009"]})
    assert match_of(rules, _ACTION, _ask("AR", _SALE, operator="OP009"), _APP) == "operator"
    assert allows(rules, _ACTION, _ask("AR", _SALE, operator="op001"), _APP) is False


@pytest.mark.parametrize("flag", (None, "AP", "ar", "", 1, ["AR"]))
def test_sale_invoice_requires_flag_ar(flag) -> None:
    body = {**_WHO, "type": _SALE, "pz_id": _PZ_AR}
    if flag is not None:
        body["flag"] = flag
    assert allows(_rule(_SALE), _ACTION, body, _APP) is False


@pytest.mark.parametrize("flag", (None, "AR", "ap", "", 1))
def test_purchase_invoice_requires_flag_ap(flag) -> None:
    body = {**_WHO, "type": _PUR, "pz_id": _PZ_AP}
    if flag is not None:
        body["flag"] = flag
    assert allows(_rule(_PUR), _ACTION, body, _APP) is False


@pytest.mark.parametrize("kind", (None, _PUR, "ar_receipt", "Sale_invoice", "", 1))
def test_type_must_be_the_rule_voucher(kind) -> None:
    assert allows(_rule(_SALE), _ACTION, _ask("AR", kind), _APP) is False


@pytest.mark.parametrize("bad", ("true", "yes", 1, 0, []))
def test_non_bool_with_arap_unverify_is_refused(bad) -> None:
    rules = _rule(_SALE) + _unverify_rule(_SALE)
    assert allows(rules, _ACTION, _ask("AR", _SALE, with_arap_unverify=bad), _APP) is False


def test_with_arap_unverify_requires_matching_arap_unverify_rule() -> None:
    # 缺 arap_unverify 规则时拒绝；两者俱在时正式与预演均放行（销售与采购对称）。
    assert allows(_rule(_SALE), _ACTION, _ask("AR", _SALE, with_arap_unverify=True), _APP) is False
    assert allows(_unverify_rule(_SALE), _ACTION, _ask("AR", _SALE, with_arap_unverify=True), _APP) is False
    both_ar = _rule(_SALE) + _unverify_rule(_SALE)
    assert match_of(both_ar, _ACTION, _ask("AR", _SALE, with_arap_unverify=True), _APP) == "caller"
    assert allows(both_ar, _ACTION, _ask("AR", _SALE, with_arap_unverify=True, dry_run=True), _APP) is True
    both_ap = _rule(_PUR) + _unverify_rule(_PUR)
    assert match_of(both_ap, _ACTION, _ask("AP", _PUR, with_arap_unverify=True), _APP) == "caller"
    assert allows(both_ap, _ACTION, _ask("AP", _PUR, with_arap_unverify=True, dry_run=True), _APP) is True
    # 混配：主规则按操作员、弃审规则按调用系统，审计 read_only_match 记主规则种类。
    mixed = _rule(_SALE, who={"operators": ["op009"]}) + _unverify_rule(_SALE)
    assert match_of(mixed, _ACTION, _ask("AR", _SALE, operator="op009", with_arap_unverify=True), _APP) == "operator"
    assert allows(mixed, _ACTION, _ask("AR", _SALE, operator="op001", with_arap_unverify=True), _APP) is False
    # 单据类型不匹配，或用 arap_verify / verify 顶替，都拒绝。
    assert allows(_rule(_SALE) + _unverify_rule(_PUR), _ACTION, _ask("AR", _SALE, with_arap_unverify=True), _APP) is False
    for wrong_op in ("arap_verify", "verify"):
        wrong = _rule(_SALE) + _unverify_rule(_SALE, op=wrong_op)
        assert allows(wrong, _ACTION, _ask("AR", _SALE, with_arap_unverify=True), _APP) is False, wrong_op


def test_voucher_redo_and_delete_rules_do_not_widen_each_other() -> None:
    for other_op in ("voucher", "voucher_redo"):
        other = parse_exceptions(
            json.dumps([{"accounts": ["803"], "type": "arap", "op": other_op, "voucher": _SALE, "callers": [_APP]}]),
            _RO,
        )
        assert allows(other, _ACTION, _ask("AR", _SALE), _APP) is False, other_op
    made = {**_WHO, "flag": "AR", "type": _SALE, "id": 9}
    assert allows(_rule(_SALE), "co:arap/voucher", made, _APP) is False
    for path in ("voucher/redo", "process/voucher", "writeoff", "writeoff/cancel"):
        assert allows(_rule(_SALE), f"co:arap/{path}", _ask("AR", _SALE), _APP) is False, path
    assert allows(_rule(_SALE), "co:arap/voucher_delete", _ask("AR", _SALE), _APP) is False


def test_forged_rows_do_not_widen() -> None:
    for voucher in ("ar_receipt", "ap_payment", None):
        rule = ReadOnlyException(("803",), (), "arap", "voucher_delete", None, voucher, callers=(_APP,))
        assert allows((rule,), _ACTION, _ask("AR", voucher), _APP) is False, voucher
    archives = ReadOnlyException(("803",), (), "arap", "voucher_delete", ("customer",), _SALE, callers=(_APP,))
    assert allows((archives,), _ACTION, _ask("AR", _SALE), _APP) is False


# ---- 闸门（走真实路由） ----


def _app(fake, rules):
    return _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))


def test_delete_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _app(fake, _rule(_SALE) + _rule(_PUR))
    ok = client.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE))
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _PATH)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    assert (line["type"], line["op"]) == ("arap", "voucher_delete")
    assert fake.calls[-1][1]["type"] == _SALE
    ok_ap = client.post(_PATH, json=_login(flag="AP", pz_id=_PZ_AP, type=_PUR))
    assert ok_ap.status_code == 200, ok_ap.text
    # 缺 type、或同调用系统发制单 / 重做都挡在只读闸门。
    _refused(client.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR)))
    _refused(client.post("/v1/co/arap/voucher", json=_login(flag="AR", type=_SALE, id=9)))
    _refused(client.post("/v1/co/arap/voucher/redo", json=_login(flag="AR", type=_SALE, pz_id=_PZ_AR)))
    assert len(fake.calls) == 2


def test_dry_run_and_idem_and_with_arap_unverify_over_http() -> None:
    fake = DryBridge()
    only_delete = _app(fake, _rule(_SALE))
    dry = only_delete.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE, dry_run=True))
    assert dry.status_code == 200, dry.text
    assert fake.calls[-1][1]["dry_run"] is True
    idem = only_delete.post(
        _PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE), headers={"Idempotency-Key": "drop-1"}
    )
    assert idem.status_code == 200, idem.text
    # 缺 arap_unverify 例外时，with_arap_unverify: true 被 403。
    _refused(only_delete.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE, with_arap_unverify=True)))
    assert len(fake.calls) == 2
    # 两条规则都在时，正式与预演都放行并把 with_arap_unverify 转给桥。
    both = _app(fake, _rule(_SALE) + _unverify_rule(_SALE))
    real = both.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE, with_arap_unverify=True))
    assert real.status_code == 200, real.text
    assert fake.calls[-1][1]["with_arap_unverify"] is True
    dry_both = both.post(
        _PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE, with_arap_unverify=True, dry_run=True)
    )
    assert dry_both.status_code == 200, dry_both.text
    assert fake.calls[-1][1]["with_arap_unverify"] is True and fake.calls[-1][1]["dry_run"] is True


def test_write_policy_requires_voucher_delete_and_invoice_unverify(tmp_path: Path) -> None:
    def _policy_client(allow: list[dict], fake: FakeBridge):
        file = tmp_path / "policy.json"
        file.write_text(json.dumps({"version": 1, "accounts": {"803": {"allow": allow}}}), encoding="utf-8")
        client = _client(fake)
        client.app.state.write_policy = WritePolicy(str(file))
        return client

    fake = FakeBridge()
    # 原来靠 other 放行取消制单的策略不再放行。
    c_other = _policy_client([{"type": "arap", "ops": ["other"]}], fake)
    denied = c_other.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR))
    assert denied.status_code == 403 and denied.json()["error"]["code"] == "write_not_allowed"
    # 只放行 voucher_delete：普通取消制单通过，with_arap_unverify: true 被拒。
    c_drop = _policy_client([{"type": "arap", "ops": ["voucher_delete"]}], fake)
    assert c_drop.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE)).status_code == 200
    denied_unv = c_drop.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE, with_arap_unverify=True))
    assert denied_unv.status_code == 403 and denied_unv.json()["error"]["code"] == "write_not_allowed"
    # 同时放行 (arap, voucher_delete) 与 (sale_invoice, unverify)：销售发票放行，采购发票仍拒。
    c_sale = _policy_client(
        [{"type": "arap", "ops": ["voucher_delete"]}, {"type": _SALE, "ops": ["unverify"]}], fake
    )
    assert c_sale.post(_PATH, json=_login(flag="AR", pz_id=_PZ_AR, type=_SALE, with_arap_unverify=True)).status_code == 200
    denied_pur = c_sale.post(_PATH, json=_login(flag="AP", pz_id=_PZ_AP, type=_PUR, with_arap_unverify=True))
    assert denied_pur.status_code == 403 and denied_pur.json()["error"]["code"] == "write_not_allowed"
    # 放行 (purchase_invoice, unverify)：采购发票放行。
    c_pur = _policy_client(
        [{"type": "arap", "ops": ["voucher_delete"]}, {"type": _PUR, "ops": ["unverify"]}], fake
    )
    assert c_pur.post(_PATH, json=_login(flag="AP", pz_id=_PZ_AP, type=_PUR, with_arap_unverify=True)).status_code == 200
