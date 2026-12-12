"""只读例外 type=arap、op=writeoff_cancel：只开放应收侧取消核销 arap/writeoff/cancel（voucher 只能是 ar_receipt）。

请求体没有 receipt，按请求体 flag 比较：只认 AR，付款核销 AP 的取消、缺 flag 都不放行；
路径须恰为 arap/writeoff/cancel、写入分类是 (arap, writeoff_cancel)；writeoff 规则不连带放行取消，取消规则不连带放行核销；
取消制单 arap/voucher/delete、取消处理 arap/process/cancel、自动核销 arap/writeoff/auto 等其它 arap 路由不放行。
与桥 ReadOnlyExceptionArapSelfTest（取消核销部分）同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_arap_ops import CANCEL_VOUCHERS, arap_kinds, arap_route
from u8co_api.readonly_exceptions import ReadOnlyException, allows, match_of, parse_exceptions

_APP = "app-a"
_BASE = {"accounts": ["803"], "type": "arap", "op": "writeoff_cancel"}
_WHO = {"acc": "803", "operator": "op001"}
_AR = "ar_receipt"
_ACTION = "co:arap/writeoff/cancel"
_PATH = "/v1/co/arap/writeoff/cancel"
_AR_NO = "HXAR0000000000001"
_AP_NO = "HXAP0000000000001"


def _rule(voucher: str | None = _AR, who: dict | None = None, **over) -> tuple:
    item = {**_BASE, **(who if who is not None else {"callers": [_APP]}), **over}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(flag: str = "AR", **extra) -> dict:
    return {**_WHO, "flag": flag, "cancel_no": _AR_NO if flag == "AR" else _AP_NO, **extra}


# ---- 解析 ----


def test_registry_and_route() -> None:
    assert CANCEL_VOUCHERS == (_AR,)
    assert arap_kinds("writeoff_cancel") == (_AR,)
    assert arap_route("writeoff_cancel") == _ACTION
    assert arap_route("writeoff") == "co:arap/writeoff"
    assert arap_route("voucher") == "co:arap/voucher"


def test_caller_row_parses_and_summarises() -> None:
    (item,) = _rule()
    assert (item.type, item.op, item.voucher) == ("arap", "writeoff_cancel", _AR)
    assert (item.callers, item.operators) == ((_APP,), ())
    assert item.summary() == {**_BASE, "callers": [_APP], "voucher": _AR}


def test_operator_row_parses() -> None:
    (item,) = _rule(who={"operators": ["op009"]})
    assert item.summary() == {**_BASE, "operators": ["op009"], "voucher": _AR}


@pytest.mark.parametrize("voucher", ("ap_payment", "sale_invoice", "AR_RECEIPT", "", 1))
def test_other_vouchers_stop_the_process(voucher) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "voucher": voucher}])
    _exits(raw, _RO, "voucher 在 type=arap 的 op=writeoff_cancel 时只能是 ar_receipt")


def test_voucher_is_required() -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP]}]), _RO, "voucher 在 type=arap 时必须给出")


@pytest.mark.parametrize("op", ("writeoff/cancel", "cancel", "Writeoff_cancel", "voucher/delete", "process/cancel"))
def test_other_cancel_ops_stop_the_process(op: str) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "voucher": _AR, "op": op}])
    _exits(raw, _RO, "op 在 type=arap 时只能是")


# ---- allows / match_of ----


def test_ar_cancel_is_allowed_for_the_listed_caller() -> None:
    assert match_of(_rule(), _ACTION, _ask(), _APP) == "caller"
    # 预演与正式同一判定；操作员不限。
    assert allows(_rule(), _ACTION, _ask(operator="OP009", dry_run=True), _APP) is True


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rule(who={"operators": ["op009"]})
    assert match_of(rules, _ACTION, _ask(operator="OP009"), _APP) == "operator"
    assert allows(rules, _ACTION, _ask(operator="op001"), _APP) is False


def test_ap_side_is_refused() -> None:
    rules = _rule()
    assert allows(rules, _ACTION, _ask("AP"), _APP) is False
    # flag 与核销号前缀不一致的请求：flag 为 AP 就不放行（路由自己还会 400 / 422）。
    assert allows(rules, _ACTION, {**_WHO, "flag": "AP", "cancel_no": _AR_NO}, _APP) is False


@pytest.mark.parametrize("flag", (None, "ar", "Ar", "", "AR ", 1, True, ["AR"], {"AR": 1}))
def test_flag_must_be_exactly_ar(flag) -> None:
    body = {**_WHO, "cancel_no": _AR_NO}
    if flag is not None:
        body["flag"] = flag
    assert allows(_rule(), _ACTION, body, _APP) is False


def test_wrong_account_or_caller_is_refused() -> None:
    rules = _rule()
    assert allows(rules, _ACTION, {**_ask(), "acc": "801"}, _APP) is False
    for trust in ("tool", "App-A", "", None):
        assert allows(rules, _ACTION, _ask(), trust) is False, trust


def test_other_arap_routes_are_refused_with_the_same_caller() -> None:
    rules = _rule()
    body = {**_ask(), "pz_id": "AR0000000000001", "receipt": {"type": _AR, "id": 5}, "type": "sale_invoice"}
    for path in ("voucher/delete", "process/cancel", "writeoff/auto", "writeoff", "voucher", "exchange_gain/cancel"):
        assert allows(rules, f"co:arap/{path}", body, _APP) is False, path
    assert allows(rules, _ACTION + "/", _ask(), _APP) is False
    assert allows(rules, "co:arap/writeoff_cancel", _ask(), _APP) is False


def test_writeoff_and_cancel_rules_do_not_widen_each_other() -> None:
    writeoff = parse_exceptions(
        json.dumps([{"accounts": ["803"], "type": "arap", "op": "writeoff", "voucher": _AR, "callers": [_APP]}]), _RO
    )
    assert allows(writeoff, _ACTION, _ask(), _APP) is False
    receipt = {**_WHO, "receipt": {"type": _AR, "id": 5, "line_id": 7}, "items": []}
    assert allows(_rule(), "co:arap/writeoff", receipt, _APP) is False


def test_forged_rows_do_not_widen() -> None:
    for voucher in ("ap_payment", "sale_invoice", None):
        rule = ReadOnlyException(("803",), (), "arap", "writeoff_cancel", None, voucher, callers=(_APP,))
        assert allows((rule,), _ACTION, _ask(), _APP) is False, voucher
        assert allows((rule,), _ACTION, _ask("AP"), _APP) is False, voucher
    both = ReadOnlyException(("803",), ("op001",), "arap", "writeoff_cancel", None, _AR, callers=(_APP,))
    assert allows((both,), _ACTION, _ask(), _APP) is False
    archives = ReadOnlyException(("803",), (), "arap", "writeoff_cancel", ("customer",), _AR, callers=(_APP,))
    assert allows((archives,), _ACTION, _ask(), _APP) is False


# ---- 闸门（走真实路由） ----


def _app(fake, rules):
    return _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))


def _cancel(flag: str = "AR", **extra) -> dict:
    return _login(flag=flag, cancel_no=_AR_NO if flag == "AR" else _AP_NO, **extra)


def test_ar_cancel_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _app(fake, _rule())
    ok = client.post(_PATH, json=_cancel())
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _PATH)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    assert fake.calls[-1][1]["caller_trust"] == _APP
    # AP 取消、同调用系统的取消制单都挡在闸门。
    _refused(client.post(_PATH, json=_cancel("AP")))
    _refused(client.post("/v1/co/arap/voucher/delete", json=_login(flag="AR", pz_id="AR0000000000001")))
    assert len(fake.calls) == 1


def test_other_caller_is_refused_over_http() -> None:
    fake = FakeBridge()
    # support 的缺省信任项 name 是 tool。
    _refused(_gated(fake, read_only_exceptions=_rule()).post(_PATH, json=_cancel()))
    assert fake.calls == []


def test_other_account_is_refused_over_http() -> None:
    fake = FakeBridge()
    rules = parse_exceptions(
        json.dumps([{**_BASE, "accounts": ["804"], "callers": [_APP], "voucher": _AR}]), ("803", "804")
    )
    _refused(_app(fake, rules).post(_PATH, json=_cancel()))
    assert fake.calls == []


def test_dry_run_and_replay_use_the_same_gate() -> None:
    fake = FakeBridge()
    client = _app(fake, _rule())
    _refused(client.post(_PATH, json=_cancel("AP", dry_run=True)))
    _refused(client.post(_PATH, json=_cancel("AP"), headers={"Idempotency-Key": "replay-ap"}))
    assert fake.calls == []
    dry = client.post(_PATH, json=_cancel(dry_run=True))
    assert dry.status_code != 403, dry.text
    assert fake.calls[0][1]["dry_run"] is True


def test_health_lists_cancel_row() -> None:
    client = _app(FakeBridge(), _rule())
    data = client.get("/v1/co/health").json()
    assert data["api_read_only_exceptions"] == [{**_BASE, "callers": [_APP], "voucher": _AR}]
