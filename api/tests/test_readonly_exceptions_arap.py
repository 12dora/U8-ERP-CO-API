"""只读例外 type=arap：只开放手工核销 arap/writeoff（收款单 ar_receipt 或付款单 ap_payment，一项一对）。

op 是 writeoff 时 voucher 必须写且是 ar_receipt 或 ap_payment（制单 op=voucher 见 test_readonly_exceptions_arap_voucher）；
operators 或 callers 恰好一个。路径须恰为
arap/writeoff、写入分类是 (arap, writeoff)、请求体 receipt.type 须等于 voucher；自动核销 writeoff/auto 和其它 arap 路由不能开放；
取消核销 op=writeoff_cancel 见 test_readonly_exceptions_arap_cancel，writeoff 规则不连带放行它。与桥 ReadOnlyExceptionArapSelfTest 同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_arap_ops import ARAP_OPS, ARAP_VOUCHERS
from u8co_api.readonly_exceptions import ReadOnlyException, allows, caller_allowed, match_of, parse_exceptions

_APP = "app-a"
_BASE = {"accounts": ["803"], "type": "arap"}
_WHO = {"acc": "803", "operator": "op001"}
_AR = "ar_receipt"
_AP = "ap_payment"
_PATH = "/v1/co/arap/writeoff"
_INV = {"type": "sale_invoice", "id": 9, "line_id": 11, "amount": 1.25}
_PAY = {"type": "purchase_invoice", "id": 4, "amount": 10}
_CLOSED = ("writeoff/auto", "writeoff/cancel", "voucher", "merge", "transfer", "red_offset", "bad_debt")


def _rule(voucher: str | None = _AR, who: dict | None = None, op: str = "writeoff", **over) -> tuple:
    item = {**_BASE, **(who if who is not None else {"callers": [_APP]}), "op": op, **over}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(voucher: str = _AR, **extra) -> dict:
    return {**_WHO, "receipt": {"type": voucher, "id": 5, "line_id": 7}, "items": [_INV], **extra}


# ---- 解析 ----


def test_arap_registry_is_closed() -> None:
    assert ARAP_OPS == ("writeoff", "voucher", "writeoff_cancel", "voucher_redo", "voucher_delete")
    assert ARAP_VOUCHERS == (_AR, _AP)
    assert caller_allowed("arap", "writeoff")
    assert caller_allowed("arap", "voucher")
    assert caller_allowed("arap", "writeoff_cancel")
    assert caller_allowed("arap", "voucher_redo")
    assert caller_allowed("arap", "voucher_delete")
    assert not caller_allowed("arap", "voucher/delete")


@pytest.mark.parametrize("voucher", ARAP_VOUCHERS)
def test_caller_row_parses_and_summarises(voucher: str) -> None:
    (item,) = _rule(voucher)
    assert (item.type, item.op, item.voucher) == ("arap", "writeoff", voucher)
    assert (item.callers, item.operators) == ((_APP,), ())
    assert item.summary() == {**_BASE, "callers": [_APP], "op": "writeoff", "voucher": voucher}


def test_operator_row_parses_and_summarises() -> None:
    (item,) = _rule(_AP, who={"operators": ["op009"]})
    assert item.summary() == {**_BASE, "operators": ["op009"], "op": "writeoff", "voucher": _AP}


@pytest.mark.parametrize("op", ("writeoff/auto", "writeoff/cancel", "auto", "cancel", "voucher/delete", "process", "Writeoff"))
def test_other_arap_ops_stop_the_process(op: str) -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": op, "voucher": _AR}]), _RO, "op 在 type=arap 时只能是")


@pytest.mark.parametrize("voucher", ("sale_invoice", "ar_bill", "AR_RECEIPT", "AR", "", None, 1))
def test_other_vouchers_stop_the_process(voucher) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "op": "writeoff", "voucher": voucher}])
    _exits(raw, _RO, "voucher 在 type=arap 的 op=writeoff 时只能是")


def test_voucher_is_required() -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": "writeoff"}]), _RO, "voucher 在 type=arap 时必须给出")


@pytest.mark.parametrize(
    ("over", "text"),
    (
        ({"archives": ["customer"]}, "archives 只能用于 type=archives"),
        ({"amount": 1}, "不认识的键"),
        ({"accounts": ["801"]}, "不在 U8CO_READONLY_ACCOUNTS"),
        ({"operators": ["op009"]}, "恰好写 operators 或 callers 之一"),
        ({"callers": ["sha256"]}, "信任项的 name"),
        ({"callers": []}, "callers"),
    ),
)
def test_invalid_rows_stop_the_process(over: dict, text: str) -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": "writeoff", "voucher": _AR, **over}]), _RO, text)


# ---- allows / match_of ----


def test_caller_row_admits_any_operator() -> None:
    rules = _rule()
    for operator in ("op001", "op002", "OP009"):
        assert match_of(rules, "co:arap/writeoff", _ask(operator=operator), _APP) == "caller"


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rule(who={"operators": ["op009"]})
    assert match_of(rules, "co:arap/writeoff", _ask(operator="OP009"), _APP) == "operator"
    assert allows(rules, "co:arap/writeoff", _ask(operator="op001"), _APP) is False


def test_ap_request_is_refused_under_an_ar_rule() -> None:
    rules = _rule(_AR)
    assert allows(rules, "co:arap/writeoff", _ask(_AP, items=[_PAY]), _APP) is False
    assert allows(_rule(_AP), "co:arap/writeoff", _ask(_AR), _APP) is False
    assert allows(_rule(_AP), "co:arap/writeoff", _ask(_AP, items=[_PAY]), _APP) is True


def test_other_arap_routes_are_refused() -> None:
    rules = _rule(_AR) + _rule(_AP)
    for path in _CLOSED:
        assert allows(rules, f"co:arap/{path}", _ask(flag="AR", cancel_no="HXAR1"), _APP) is False, path
    assert allows(rules, "co:arap/writeoff/", _ask(), _APP) is False
    assert allows(rules, "co:vouchers/verify", {**_ask(), "type": _AR, "action": "verify"}, _APP) is False


def test_receipt_type_must_match_exactly() -> None:
    rules = _rule()
    assert allows(rules, "co:arap/writeoff", _ask("Ar_receipt"), _APP) is False
    assert allows(rules, "co:arap/writeoff", {**_WHO, "items": [_INV]}, _APP) is False
    assert allows(rules, "co:arap/writeoff", {**_WHO, "receipt": _AR, "items": [_INV]}, _APP) is False
    assert allows(rules, "co:arap/writeoff", {**_WHO, "receipt": [{"type": _AR}], "items": [_INV]}, _APP) is False
    assert allows(rules, "co:arap/writeoff", {**_WHO, "receipt": None, "items": [_INV]}, _APP) is False
    # 顶层 type 不算：只看 receipt.type。
    assert allows(rules, "co:arap/writeoff", {**_WHO, "type": _AR, "receipt": {"id": 5}}, _APP) is False


def test_wrong_account_or_caller_is_refused() -> None:
    rules = _rule()
    assert allows(rules, "co:arap/writeoff", {**_ask(), "acc": "801"}, _APP) is False
    for trust in ("tool", "App-A", "", None):
        assert allows(rules, "co:arap/writeoff", _ask(), trust) is False, trust


def test_forged_rows_do_not_widen() -> None:
    for op, voucher in (("cancel", _AR), ("writeoff/auto", _AR), ("writeoff", "sale_invoice"), ("writeoff", None)):
        rule = ReadOnlyException(("803",), (), "arap", op, None, voucher, callers=(_APP,))
        assert allows((rule,), f"co:arap/{op}", _ask(), _APP) is False, (op, voucher)
    both = ReadOnlyException(("803",), ("op001",), "arap", "writeoff", None, _AR, callers=(_APP,))
    assert allows((both,), "co:arap/writeoff", _ask(), _APP) is False
    archives = ReadOnlyException(("803",), (), "arap", "writeoff", ("customer",), _AR, callers=(_APP,))
    assert allows((archives,), "co:arap/writeoff", _ask(), _APP) is False


# ---- 闸门（走真实路由） ----


def _app(fake, rules):
    return _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))


def _wo(voucher: str = _AR, **extra) -> dict:
    items = [_INV] if voucher == _AR else [_PAY]
    return _login(receipt={"type": voucher, "id": 5, "line_id": 7}, items=items, **extra)


def test_caller_row_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _app(fake, _rule())
    ok = client.post(_PATH, json=_wo())
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _PATH)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    assert fake.calls[-1][1]["caller_trust"] == _APP
    _refused(client.post(_PATH, json=_wo(_AP)))
    assert len(fake.calls) == 1


def test_operator_row_over_http(capsys) -> None:
    fake = FakeBridge()
    # support 的缺省信任项 name 是 tool：按操作员放行，与调用系统无关。
    client = _gated(fake, read_only_exceptions=_rule(who={"operators": ["op009"]}))
    ok = client.post(_PATH, json=_wo(operator="OP009"))
    assert ok.status_code == 200, ok.text
    assert audit_line(capsys.readouterr().out, _PATH)["read_only_match"] == "operator"
    _refused(client.post(_PATH, json=_wo(operator="op001")))
    assert len(fake.calls) == 1


def test_auto_and_cancel_are_refused_over_http() -> None:
    fake = FakeBridge()
    client = _app(fake, _rule(_AR) + _rule(_AP))
    auto = _login(flag="AR", partner="C900001", receipt={"type": _AR, "id": 5})
    _refused(client.post("/v1/co/arap/writeoff/auto", json=auto))
    _refused(client.post("/v1/co/arap/writeoff/cancel", json=_login(flag="AR", cancel_no="HXAR0000000000001")))
    assert fake.calls == []


def test_other_trust_entry_is_refused_over_http() -> None:
    fake = FakeBridge()
    # support 的缺省信任项 name 是 tool。
    _refused(_gated(fake, read_only_exceptions=_rule()).post(_PATH, json=_wo()))
    assert fake.calls == []


def test_dry_run_passes_the_gate_like_a_real_call() -> None:
    fake = FakeBridge()
    client = _app(fake, _rule())
    dry = client.post(_PATH, json=_wo(dry_run=True))
    # 只看是否穿过只读闸门、按预演转给了桥。
    assert dry.status_code != 403, dry.text
    assert fake.calls[0][1]["dry_run"] is True
    # 预演同样必须命中同一单据类型。
    _refused(client.post(_PATH, json=_wo(_AP, dry_run=True)))
    assert len(fake.calls) == 1


def test_idempotent_replay_goes_through_the_same_gate() -> None:
    fake = FakeBridge()
    client = _app(fake, _rule())
    _refused(client.post(_PATH, json=_wo(_AP), headers={"Idempotency-Key": "replay-ap"}))
    assert fake.calls == []
    ok = client.post(_PATH, json=_wo(), headers={"Idempotency-Key": "replay-ar"})
    assert ok.status_code != 403, ok.text


def test_health_lists_arap_rows() -> None:
    client = _app(FakeBridge(), _rule(_AP))
    data = client.get("/v1/co/health").json()
    assert data["api_read_only_exceptions"] == [{**_BASE, "callers": [_APP], "op": "writeoff", "voucher": _AP}]
