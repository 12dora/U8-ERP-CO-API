"""只读例外 type=vouchers 的原有写法：create / update / close / verify / generate / delete
按 (op, voucher) 一对一放行。delete 有销售订单、发货单、销售出库单、销售发票（含预演），到货单等其它单据的删除仍拒绝；
采购订单、采购入库单的各对在 test_readonly_exceptions_purchase。
update 有销售订单、发货单、销售出库单（含预演），互不连带。
销售发票：verify 只是复核（不含应收审核 arap_*），generate 只认参照发货单（含多来源 sources），不连带放行发货单那一对。
销售出库单：generate 只认参照发货单，参照退货单的红字出库不放行；update、verify（审核与弃审）、delete 各自开放。
解析（缺 voucher、未知的对、键用错都让进程起不来）、allows 的判定（路径、请求体 type、action、生单来源、操作员、账套）、
走真实路由的闸门与预演。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.test_readonly_exceptions import _ITEM, _RO, _exits
from u8co_api.readonly_exceptions import allows, parse_exceptions

_BASE = {**_ITEM, "type": "vouchers"}
_WHO = {"acc": "803", "operator": "op009"}
# (op, voucher) 与一个能放行的请求体（type 之外的部分）。
_PAIRS = (
    ("create", "sale_order", {}),
    ("update", "sale_order", {}),
    ("close", "sale_order", {"action": "close"}),
    ("verify", "sale_order", {"action": "verify"}),
    ("verify", "sale_order", {"action": "unverify"}),
    ("verify", "dispatch", {"action": "verify"}),
    ("verify", "dispatch", {"action": "unverify"}),
    ("generate", "dispatch", {}),
    ("generate", "dispatch", {"source_type": "sale_order"}),
    ("verify", "sale_invoice", {"action": "verify"}),
    ("verify", "sale_invoice", {"action": "unverify"}),
    ("generate", "sale_invoice", {}),
    ("generate", "sale_invoice", {"source_type": "dispatch"}),
    ("generate", "sale_invoice", {"sources": [{"id": 7, "lines": [{"source_line_id": 1, "quantity": 1}]}]}),
    ("delete", "sale_order", {}),
    ("delete", "sale_order", {"dry_run": True}),
    ("delete", "dispatch", {}),
    ("delete", "dispatch", {"dry_run": True}),
    ("update", "dispatch", {}),
    ("update", "dispatch", {"dry_run": True}),
    ("generate", "sale_out", {}),
    ("generate", "sale_out", {"source_type": "dispatch"}),
    ("generate", "sale_out", {"dry_run": True}),
    ("update", "sale_out", {}),
    ("update", "sale_out", {"dry_run": True}),
    ("verify", "sale_out", {"action": "verify"}),
    ("verify", "sale_out", {"action": "unverify"}),
    ("delete", "sale_out", {}),
    ("delete", "sale_out", {"dry_run": True}),
    ("delete", "sale_invoice", {}),
    ("delete", "sale_invoice", {"dry_run": True}),
    ("update", "sale_invoice", {}),
    ("update", "sale_invoice", {"dry_run": True}),
    ("create", "ar_bill", {}),
    ("create", "ar_bill", {"dry_run": True}),
    ("verify", "ar_bill", {"action": "verify"}),
    ("verify", "ar_bill", {"action": "unverify"}),
    ("delete", "ar_bill", {}),
)


def _rule(op: str, voucher: str | None, **over) -> tuple:
    item = {**_BASE, "op": op, **over}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(voucher: str, **extra) -> dict:
    return {**_WHO, "type": voucher, **extra}


# ---- 解析 ----


@pytest.mark.parametrize(("op", "voucher"), sorted({(op, voucher) for op, voucher, _ in _PAIRS}))
def test_each_pair_parses_and_summarises(op: str, voucher: str) -> None:
    (item,) = _rule(op, voucher)
    assert item.summary() == {**_BASE, "op": op, "voucher": voucher}


@pytest.mark.parametrize("op", ("create", "update", "close", "verify", "generate", "delete"))
def test_missing_voucher_stops_the_process(op: str) -> None:
    _exits(json.dumps([{**_BASE, "op": op}]), _RO, f"voucher 在 op={op} 时必须给出")


@pytest.mark.parametrize(
    ("op", "voucher"),
    (
        ("create", "dispatch"),
        ("create", "Sale_Order"),
        ("update", "sale_return"),
        ("close", "purchase_order"),
        ("verify", "arrival"),
        ("generate", "sale_return"),
        ("create", "sale_invoice"),
        ("close", "sale_invoice"),
        ("generate", "sale_order"),
        ("create", ""),
        ("create", None),
        ("create", ["sale_order"]),
        ("head_fix", "sale_order"),
        ("so_defines", "dispatch"),
        ("delete", "sale_return"),
        ("delete", "arrival"),
        ("delete", "Dispatch"),
        ("update", "ar_bill"),
        ("arap_verify", "ar_bill"),
        ("create", "ap_bill"),
        ("delete", "ap_bill"),
    ),
)
def test_unknown_pair_stops_the_process(op: str, voucher) -> None:
    _exits(json.dumps([{**_BASE, "op": op, "voucher": voucher}]), _RO, f"voucher 在 op={op} 时只能是")


@pytest.mark.parametrize("op", ("Delete", "lock", "open", "unverify", "Create", "generate "))
def test_unregistered_voucher_op_stops_the_process(op: str) -> None:
    raw = json.dumps([{**_BASE, "op": op, "voucher": "sale_order"}])
    _exits(raw, _RO, "type=vouchers 时只能是 head_fix、so_defines")


def test_fixed_ops_omit_or_accept_the_matching_voucher() -> None:
    assert _rule("head_fix", None)[0].ids == _rule("head_fix", "dispatch")[0].ids == ("vouchers/head_fix:dispatch",)
    assert _rule("so_defines", "sale_order")[0].summary()["voucher"] == "sale_order"
    assert "voucher" not in _rule("so_defines", None)[0].summary()


def test_voucher_key_is_refused_on_archives_rules() -> None:
    _exits(json.dumps([{**_ITEM, "voucher": "sale_order"}]), _RO, "voucher 只能用于 type=vouchers")


def test_archives_key_is_refused_on_the_new_voucher_ops() -> None:
    raw = json.dumps([{**_BASE, "op": "create", "voucher": "sale_order", "archives": ["customer"]}])
    _exits(raw, _RO, "archives 只能用于 type=archives")


def test_new_pairs_still_need_read_only_accounts() -> None:
    raw = json.dumps([{**_BASE, "op": "create", "voucher": "sale_order", "accounts": ["801"]}])
    _exits(raw, _RO, "不在 U8CO_READONLY_ACCOUNTS")


# ---- allows ----


@pytest.mark.parametrize(("op", "voucher", "extra"), _PAIRS)
def test_each_pair_admits_the_listed_operator_only(op: str, voucher: str, extra: dict) -> None:
    rules = _rule(op, voucher)
    action = "co:vouchers/" + op
    assert allows(rules, action, _ask(voucher, **extra)) is True
    assert allows(rules, action, _ask(voucher, **extra, operator="OP009")) is True
    assert allows(rules, action, _ask(voucher, **extra, operator="op001")) is False
    assert allows(rules, action, _ask(voucher, **extra, acc="801")) is False
    assert allows(rules, action, _ask("purchase_order", **extra)) is False
    assert allows(rules, action, {**_WHO, **extra}) is False


@pytest.mark.parametrize(("op", "voucher", "extra"), _PAIRS)
def test_each_pair_opens_no_other_path(op: str, voucher: str, extra: dict) -> None:
    rules = _rule(op, voucher)
    payload = _ask(voucher, **extra)
    for path in (
        "create",
        "update",
        "close",
        "verify",
        "generate",
        "delete",
        "lock",
        "head_fix",
        "so_defines",
        op + "/x",
        op + "2",
    ):
        if path != op:
            assert allows(rules, "co:vouchers/" + path, payload) is False, path
    # 旧版审核路由执行的就是 vouchers/verify 的同一操作，只有审核例外放行它。
    old = ("co:sale-orders/verify", "co:dispatches/verify") if op != "verify" else ()
    for action in (*old, "co:archives/" + op, ""):
        assert allows(rules, action, payload) is False, action


def test_create_for_sale_order_does_not_open_dispatch_create() -> None:
    rules = _rule("create", "sale_order")
    assert allows(rules, "co:vouchers/create", _ask("sale_order")) is True
    for other in ("dispatch", "sale_invoice", "purchase_order", "Sale_Order", " sale_order"):
        assert allows(rules, "co:vouchers/create", _ask(other)) is False, other
    assert allows(rules, "co:vouchers/create", {**_WHO, "type": None}) is False


def test_verify_opens_only_the_listed_voucher() -> None:
    so = _rule("verify", "sale_order")
    assert allows(so, "co:vouchers/verify", _ask("dispatch", action="verify")) is False
    dispatch = _rule("verify", "dispatch")
    assert allows(dispatch, "co:vouchers/verify", _ask("sale_order", action="verify")) is False


def test_verify_refuses_unknown_actions_and_close_does_not_open_open() -> None:
    verify = _rule("verify", "sale_order")
    for action in (None, "", "Verify", "close"):
        payload = _ask("sale_order") if action is None else _ask("sale_order", action=action)
        assert allows(verify, "co:vouchers/verify", payload) is False, action
    close = _rule("close", "sale_order")
    assert allows(close, "co:vouchers/close", _ask("sale_order", action="open")) is False
    assert allows(close, "co:vouchers/close", _ask("sale_order")) is False


def test_generate_needs_the_sale_order_source() -> None:
    rules = _rule("generate", "dispatch")
    assert allows(rules, "co:vouchers/generate", _ask("dispatch")) is True
    for source in ("dispatch", "sale_return", "Sale_Order", "", None, 1):
        payload = _ask("dispatch", source_type=source)
        assert allows(rules, "co:vouchers/generate", payload) is False, source
    assert allows(rules, "co:vouchers/generate", _ask("sale_out", source_type="dispatch")) is False


def test_sale_invoice_verify_is_review_only() -> None:
    # 销售发票的 arap_verify / arap_unverify（应收审核）是另外的操作，不放行。
    rules = _rule("verify", "sale_invoice")
    for action in ("arap_verify", "arap_unverify", "close", None):
        payload = _ask("sale_invoice") if action is None else _ask("sale_invoice", action=action)
        assert allows(rules, "co:vouchers/verify", payload) is False, action
    assert allows(rules, "co:vouchers/verify", _ask("dispatch", action="verify")) is False
    assert allows(_rule("verify", "dispatch"), "co:vouchers/verify", _ask("sale_invoice", action="verify")) is False


def test_delete_opens_only_the_listed_voucher() -> None:
    so = _rule("delete", "sale_order")
    assert allows(so, "co:vouchers/delete", _ask("sale_order")) is True
    assert allows(so, "co:vouchers/delete", _ask("sale_order", dry_run=True)) is True
    for other in ("dispatch", "sale_invoice", "purchase_order", "Sale_Order"):
        assert allows(so, "co:vouchers/delete", _ask(other)) is False, other
    dispatch = _rule("delete", "dispatch")
    assert allows(dispatch, "co:vouchers/delete", _ask("dispatch")) is True
    assert allows(dispatch, "co:vouchers/delete", _ask("sale_order")) is False
    # 删除规则不连带放行新增、关闭、审核、锁定，也不放行档案删除。
    for path in ("create", "close", "verify", "lock", "head_fix"):
        assert allows(dispatch, "co:vouchers/" + path, _ask("dispatch", action="verify")) is False, path
    assert allows(dispatch, "co:archives/delete", {**_ask("dispatch"), "archive": "district_class"}) is False
