"""只读例外 type=arap、op=voucher：开放应收应付制单 arap/voucher（一项一对，单据类型见 VOUCHER_KINDS）。

voucher 必须写；单张（id）与合并制单（ids，各项 type 相同）都放行，按请求体 type 与 ids[].type 比较；
取消制单 arap/voucher/delete、处理制单 arap/process/voucher 不开放；核销规则不开放制单，制单规则不开放核销。
与桥 ReadOnlyArapVoucherSelfTest 同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_arap_ops import VOUCHER_KINDS, arap_kinds
from u8co_api.readonly_exceptions import ReadOnlyException, allows, match_of, parse_exceptions

_APP = "app-a"
_BASE = {"accounts": ["803"], "type": "arap"}
_WHO = {"acc": "803", "operator": "op001"}
_INV = "sale_invoice"
_PATH = "/v1/co/arap/voucher"


def _rule(voucher: str | None = _INV, who: dict | None = None, op: str = "voucher") -> tuple:
    item = {**_BASE, **(who if who is not None else {"callers": [_APP]}), "op": op}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _single(kind: str = _INV, **extra) -> dict:
    return {**_WHO, "flag": "AR", "type": kind, "id": 7, **extra}


def _merge(first: str = _INV, second: str = _INV) -> dict:
    return {**_WHO, "flag": "AR", "type": first, "ids": [{"type": first, "id": 7}, {"type": second, "id": 8}]}


# ---- 解析 ----


def test_voucher_kinds() -> None:
    assert VOUCHER_KINDS == ("sale_invoice", "ar_receipt", "purchase_invoice", "ap_payment")
    assert arap_kinds("voucher") == VOUCHER_KINDS
    assert arap_kinds("voucher/delete") == ()


@pytest.mark.parametrize("voucher", VOUCHER_KINDS)
def test_each_kind_parses_and_summarises(voucher: str) -> None:
    (item,) = _rule(voucher)
    assert (item.type, item.op, item.voucher, item.callers) == ("arap", "voucher", voucher, (_APP,))
    assert item.summary() == {**_BASE, "callers": [_APP], "op": "voucher", "voucher": voucher}


def test_operator_row_parses() -> None:
    (item,) = _rule(who={"operators": ["op009"]})
    assert item.operators == ("op009",)


@pytest.mark.parametrize("voucher", ("ar_bill", "Sale_Invoice", "sale_order", "", 1))
def test_other_vouchers_stop_the_process(voucher) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "op": "voucher", "voucher": voucher}])
    _exits(raw, _RO, "voucher 在 type=arap 的 op=voucher 时只能是")


def test_voucher_is_required() -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": "voucher"}]), _RO, "voucher 在 type=arap 时必须给出")


def test_writeoff_still_rejects_invoices() -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "op": "writeoff", "voucher": _INV}])
    _exits(raw, _RO, "voucher 在 type=arap 的 op=writeoff 时只能是")


# ---- 判定 ----


def test_single_and_merge_are_admitted() -> None:
    rules = _rule()
    assert match_of(rules, "co:arap/voucher", _single(), _APP) == "caller"
    assert match_of(rules, "co:arap/voucher", _merge(), _APP) == "caller"
    assert match_of(rules, "co:arap/voucher", _single(dry_run=True), _APP) == "caller"


def test_other_kinds_and_mixed_ids_are_refused() -> None:
    rules = _rule()
    assert allows(rules, "co:arap/voucher", _single("ar_receipt"), _APP) is False
    assert allows(rules, "co:arap/voucher", _single("Sale_Invoice"), _APP) is False
    assert allows(rules, "co:arap/voucher", _merge(_INV, "purchase_invoice"), _APP) is False
    assert allows(rules, "co:arap/voucher", {**_single(), "ids": "7,8"}, _APP) is False
    assert allows(rules, "co:arap/voucher", {**_single(), "ids": [7, 8]}, _APP) is False
    assert allows(rules, "co:arap/voucher", {**_WHO, "flag": "AR", "id": 7}, _APP) is False


def test_other_routes_and_callers_are_refused() -> None:
    rules = _rule()
    drop = {**_WHO, "flag": "AR", "pz_id": "AR0000000000001"}
    assert allows(rules, "co:arap/voucher/delete", drop, _APP) is False
    assert allows(rules, "co:arap/process/voucher", _single(), _APP) is False
    assert allows(rules, "co:arap/writeoff", {**_WHO, "receipt": {"type": _INV, "id": 5}}, _APP) is False
    assert allows(rules, "co:arap/voucher/", _single(), _APP) is False
    for trust in ("tool", "App-A", "", None):
        assert allows(rules, "co:arap/voucher", _single(), trust) is False, trust
    assert allows(rules, "co:arap/voucher", {**_single(), "acc": "801"}, _APP) is False


def test_writeoff_rule_does_not_open_voucher() -> None:
    rules = _rule("ar_receipt", op="writeoff")
    assert allows(rules, "co:arap/voucher", _single("ar_receipt"), _APP) is False


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rule(who={"operators": ["op009"]})
    assert match_of(rules, "co:arap/voucher", _single(operator="OP009"), _APP) == "operator"
    assert allows(rules, "co:arap/voucher", _single(), _APP) is False


def test_forged_rows_do_not_widen() -> None:
    bill = ReadOnlyException(("803",), (), "arap", "voucher", None, "ar_bill", callers=(_APP,))
    assert allows((bill,), "co:arap/voucher", _single("ar_bill"), _APP) is False
    drop = ReadOnlyException(("803",), (), "arap", "voucher/delete", None, _INV, callers=(_APP,))
    assert allows((drop,), "co:arap/voucher/delete", _single(), _APP) is False


# ---- 闸门（走真实路由） ----


def test_voucher_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rule(), trust=(entry(name=_APP),))
    ok = client.post(_PATH, json=_login(flag="AR", type=_INV, id=7))
    assert ok.status_code != 403, ok.text
    line = audit_line(capsys.readouterr().out, _PATH)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    _refused(client.post(_PATH, json=_login(flag="AR", type="ar_receipt", id=7)))
    _refused(client.post("/v1/co/arap/voucher/delete", json=_login(flag="AR", pz_id="AR0000000000001")))
    assert len(fake.calls) == 1


def test_merge_voucher_over_http() -> None:
    """合并制单只给 ids、不给顶层 type：由 ids 补齐后按例外放行；混入别的类型拒绝。"""
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rule(), trust=(entry(name=_APP),))
    ids = [{"type": _INV, "id": 7}, {"type": _INV, "id": 8}]
    ok = client.post(_PATH, json=_login(flag="AR", ids=ids))
    assert ok.status_code != 403, ok.text
    mixed = [{"type": _INV, "id": 7}, {"type": "ar_receipt", "id": 8}]
    assert client.post(_PATH, json=_login(flag="AR", ids=mixed)).status_code in (400, 403)
    other = [{"type": "ar_receipt", "id": 7}, {"type": "ar_receipt", "id": 8}]
    _refused(client.post(_PATH, json=_login(flag="AR", ids=other)))
    assert len(fake.calls) == 1
