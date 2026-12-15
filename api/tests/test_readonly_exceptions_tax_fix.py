"""只读例外 type=vouchers 的 tax_fix（销售发票行税额拆分修正）与 arap_verify（销售发票应收审核）。

tax_fix：单据类型固定 sale_invoice（voucher 可省，写了须一致），只能写 operators；只放行 vouchers/tax_fix，
不连带放行 vouchers/update、verify。arap_verify：voucher 必须写且只能是 sale_invoice，callers 与 operators 都可以写；
路径是 vouchers/verify，只认 action=arap_verify（arap_unverify、verify、unverify 都拒绝）；verify 规则仍不放行应收审核。
与桥 ReadOnlyTaxFixOpsSelfTest 同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _ITEM, _RO, _exits, _gated, _refused
from u8co_api.readonly_exceptions import ReadOnlyException, allows, caller_allowed, match_of, parse_exceptions
from u8co_api.readonly_voucher_ops import VOUCHER_OPS, voucher_route

_APP = "app-a"
_TAX_FIX = "/v1/co/vouchers/tax_fix"
_VERIFY = "/v1/co/vouchers/verify"
_ITEM_FIX = {**_ITEM, "type": "vouchers", "op": "tax_fix"}
_ITEM_ARAP = {"accounts": ["803"], "callers": [_APP], "type": "vouchers", "op": "arap_verify", "voucher": "sale_invoice"}
_WHO = {"acc": "803", "operator": "op009"}
_LINES = [{"id": 11, "imoney": 100.01, "expect": {"imoney": 100}}]


def _rules(*items: dict) -> tuple:
    return parse_exceptions(json.dumps(list(items)), _RO)


def _fix(**over) -> dict:
    body = _login(operator="op009", type="sale_invoice", id=1000000001, lines=json.loads(json.dumps(_LINES)))
    body.update(over)
    return body


def _audit_ask(action: str, **over) -> dict:
    body = _login(operator="op001", type="sale_invoice", id=1000000001, action=action)
    body.update(over)
    return body


# ---- 解析 ----


def test_registry_rows() -> None:
    assert VOUCHER_OPS["tax_fix"].kinds == ("sale_invoice",)
    assert VOUCHER_OPS["tax_fix"].fixed is True
    assert VOUCHER_OPS["arap_verify"].kinds == ("sale_invoice", "purchase_invoice")
    assert VOUCHER_OPS["arap_verify"].ops == ("verify",)
    assert VOUCHER_OPS["arap_verify"].actions == ("arap_verify",)
    assert VOUCHER_OPS["arap_unverify"].kinds == ("sale_invoice", "purchase_invoice")
    assert VOUCHER_OPS["arap_unverify"].ops == ("unverify",)
    assert VOUCHER_OPS["arap_unverify"].actions == ("arap_unverify",)
    assert voucher_route("arap_verify") == "co:vouchers/verify"
    assert voucher_route("arap_unverify") == "co:vouchers/verify"
    assert voucher_route("tax_fix") == "co:vouchers/tax_fix"
    assert caller_allowed("vouchers", "arap_verify")
    assert caller_allowed("vouchers", "arap_unverify")
    assert not caller_allowed("vouchers", "tax_fix")


def test_tax_fix_parses_with_or_without_voucher() -> None:
    (item,) = _rules(_ITEM_FIX)
    assert (item.type, item.op, item.voucher) == ("vouchers", "tax_fix", None)
    assert item.summary() == _ITEM_FIX
    (item,) = _rules({**_ITEM_FIX, "voucher": "sale_invoice"})
    assert item.voucher == "sale_invoice"


@pytest.mark.parametrize("voucher", ("dispatch", "Sale_Invoice", "", None))
def test_tax_fix_other_voucher_stops_the_process(voucher) -> None:
    _exits(json.dumps([{**_ITEM_FIX, "voucher": voucher}]), _RO, "voucher 在 op=tax_fix 时只能是")


def test_tax_fix_refuses_callers() -> None:
    item = {key: value for key, value in _ITEM_FIX.items() if key != "operators"}
    _exits(json.dumps([{**item, "callers": [_APP]}]), _RO, "callers 只能用于")


def test_arap_verify_parses_callers_and_operators() -> None:
    (item,) = _rules(_ITEM_ARAP)
    assert (item.op, item.voucher, item.callers, item.operators) == ("arap_verify", "sale_invoice", (_APP,), ())
    (pur,) = _rules({**_ITEM_ARAP, "voucher": "purchase_invoice"})
    assert (pur.op, pur.voucher, pur.callers) == ("arap_verify", "purchase_invoice", (_APP,))
    by_operator = {**{k: v for k, v in _ITEM_ARAP.items() if k != "callers"}, "operators": ["op009"]}
    (item,) = _rules(by_operator)
    assert item.operators == ("op009",)


@pytest.mark.parametrize(("voucher", "text"), (
    (None, "voucher 在 op=arap_verify 时必须给出"),
    ("dispatch", "voucher 在 op=arap_verify 时只能是"),
    ("sale_order", "voucher 在 op=arap_verify 时只能是"),
))
def test_arap_verify_voucher_is_required_and_limited(voucher, text: str) -> None:
    item = {key: value for key, value in _ITEM_ARAP.items() if key != "voucher"}
    if voucher is not None:
        item["voucher"] = voucher
    _exits(json.dumps([item]), _RO, text)


def test_arap_unverify_is_separate_from_arap_verify() -> None:
    (unv,) = _rules({**_ITEM_ARAP, "op": "arap_unverify"})
    assert (unv.op, unv.voucher) == ("arap_unverify", "sale_invoice")
    assert allows((unv,), "co:vouchers/verify", {**_WHO, "type": "sale_invoice", "action": "arap_unverify"}, _APP) is True
    assert allows((unv,), "co:vouchers/verify", {**_WHO, "type": "sale_invoice", "action": "arap_verify"}, _APP) is False
    assert allows(_rules(_ITEM_ARAP), "co:vouchers/verify", {**_WHO, "type": "sale_invoice", "action": "arap_unverify"}, _APP) is False


# ---- 判定 ----


def test_tax_fix_allows_only_its_route_and_type() -> None:
    rules = _rules(_ITEM_FIX)
    assert allows(rules, "co:vouchers/tax_fix", {**_WHO, "type": "sale_invoice"}) is True
    assert allows(rules, "co:vouchers/tax_fix", {**_WHO, "type": "sale_invoice", "operator": "OP009"}) is True
    assert allows(rules, "co:vouchers/tax_fix", {**_WHO, "operator": "op001", "type": "sale_invoice"}) is False
    for bad in ({}, {"type": "dispatch"}, {"type": "Sale_Invoice"}):
        assert allows(rules, "co:vouchers/tax_fix", {**_WHO, **bad}) is False, bad
    for action in ("co:vouchers/update", "co:vouchers/verify", "co:vouchers/head_fix", "co:vouchers/tax_fix/x"):
        assert allows(rules, action, {**_WHO, "type": "sale_invoice", "action": "verify"}) is False, action


def test_arap_verify_allows_only_arap_verify() -> None:
    rules = _rules(_ITEM_ARAP)
    ask = {**_WHO, "type": "sale_invoice", "action": "arap_verify"}
    assert match_of(rules, "co:vouchers/verify", ask, _APP) == "caller"
    for action in ("arap_unverify", "verify", "unverify", None):
        assert allows(rules, "co:vouchers/verify", {**ask, "action": action}, _APP) is False, action
    assert allows(rules, "co:vouchers/verify", {**ask, "type": "purchase_invoice"}, _APP) is False
    assert allows(rules, "co:vouchers/arap_verify", ask, _APP) is False
    assert allows(rules, "co:vouchers/verify", ask, "tool") is False
    assert allows(rules, "co:vouchers/verify", ask, None) is False


def test_verify_rule_still_refuses_arap_verify() -> None:
    plain = _rules({**_ITEM_ARAP, "op": "verify"})
    ask = {**_WHO, "type": "sale_invoice", "action": "arap_verify"}
    assert allows(plain, "co:vouchers/verify", ask, _APP) is False
    assert allows(plain, "co:vouchers/verify", {**ask, "action": "verify"}, _APP) is True


def test_forged_rows_do_not_widen() -> None:
    stray = ReadOnlyException(("803",), ("op009",), "vouchers", "tax_fix", None, "dispatch")
    assert allows((stray,), "co:vouchers/tax_fix", {**_WHO, "type": "dispatch"}) is False
    arap = ReadOnlyException(("803",), (), "vouchers", "arap_verify", None, "dispatch", callers=(_APP,))
    ask = {**_WHO, "type": "dispatch", "action": "arap_verify"}
    assert allows((arap,), "co:vouchers/verify", ask, _APP) is False


# ---- 闸门（走真实路由） ----


def test_tax_fix_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rules(_ITEM_FIX))
    ok = client.post(_TAX_FIX, json=_fix())
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _TAX_FIX)
    assert line["read_only_exception"] is True
    assert (line["type"], line["op"]) == ("sale_invoice", "tax_fix")
    _refused(client.post(_TAX_FIX, json=_fix(operator="op001")))
    _refused(client.post("/v1/co/vouchers/update", json=_login(operator="op009", type="sale_order", id=1, head={"cMemo": "a"})))
    _refused(client.post(_VERIFY, json=_login(operator="op009", type="sale_invoice", id=1, action="verify")))
    assert len(fake.calls) == 1


def test_tax_fix_dry_run_passes_the_gate() -> None:
    fake = FakeBridge()
    dry = _gated(fake, read_only_exceptions=_rules(_ITEM_FIX)).post(_TAX_FIX, json=_fix(dry_run=True))
    assert dry.status_code != 403, dry.text
    assert fake.calls[0][1]["dry_run"] is True


def test_arap_verify_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rules(_ITEM_ARAP), trust=(entry(name=_APP),))
    ok = client.post(_VERIFY, json=_audit_ask("arap_verify"))
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _VERIFY)
    assert line["read_only_match"] == "caller"
    _refused(client.post(_VERIFY, json=_audit_ask("arap_unverify")))
    _refused(client.post(_VERIFY, json=_audit_ask("verify")))
    _refused(client.post(_TAX_FIX, json=_fix()))
    assert len(fake.calls) == 1


def test_health_lists_the_rows() -> None:
    client = _gated(FakeBridge(), read_only_exceptions=_rules(_ITEM_FIX, _ITEM_ARAP), trust=(entry(name=_APP),))
    data = client.get("/v1/co/health").json()
    assert data["api_read_only_exceptions"] == [_ITEM_FIX, _ITEM_ARAP]
