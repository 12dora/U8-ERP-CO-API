"""写入分类：co_access 的每条写路由都登记了唯一的（type, op），op 都在封闭词表里；与桥 WriteClass.cs 的族名一致。"""

from __future__ import annotations

from decimal import Decimal

import pytest
from u8co_api.co_access import ACCESS, READ, WRITE
from u8co_api.write_class import RULES, UNCLASSIFIED_WRITES, classify, rule_ops
from u8co_api.write_policy_parse import OP_NAMES

# transactions 本身没有单一写入分类（逐步骤调 classify），这里只豁免这一条。
_WRITE_ROUTES = sorted(
    action.removeprefix("co:")
    for action, level in ACCESS.items()
    if level == WRITE and action.removeprefix("co:") not in UNCLASSIFIED_WRITES
)
_READ_ROUTES = sorted(action.removeprefix("co:") for action, level in ACCESS.items() if level == READ)
# fa_card：固定资产卡片的写入类型（卡片新增、撤销另按它分类），变动单新增 fa/changes/create 同属这一类。
_FAMILIES = {"gl", "archives", "arap", "notes", "openings", "periods", "ia", "sale_order", "dispatch", "fa_card", None}


def test_every_write_route_classifies() -> None:
    assert UNCLASSIFIED_WRITES == frozenset(("transactions",))
    assert classify("co:transactions", {"acc": "801", "operator": "op001"}) is None
    assert sorted(RULES) == _WRITE_ROUTES


@pytest.mark.parametrize("route", _WRITE_ROUTES)
def test_rule_ops_are_in_the_vocabulary(route: str) -> None:
    ops = rule_ops(route)
    assert ops and all(op in OP_NAMES for op in ops)
    assert RULES[route][0] in _FAMILIES


@pytest.mark.parametrize("route", _READ_ROUTES)
def test_read_routes_do_not_classify(route: str) -> None:
    assert classify("co:" + route, {"acc": "803", "type": "sale_order"}) is None


@pytest.mark.parametrize(
    ("route", "payload", "expected"),
    [
        ("vouchers/create", {"type": "sale_order"}, ("sale_order", "create")),
        ("vouchers/verify", {"type": "sale_invoice", "action": "arap_verify"}, ("sale_invoice", "verify")),
        ("vouchers/verify", {"type": "sale_order", "action": "unverify"}, ("sale_order", "unverify")),
        ("vouchers/close", {"type": "sale_order", "action": "open"}, ("sale_order", "open")),
        ("vouchers/lock", {"type": "sale_order", "action": "unlock"}, ("sale_order", "unlock")),
        ("vouchers/generate", {"type": "sale_out"}, ("sale_out", "generate")),
        ("intercompany/generate_buyer", {"type": "arrival"}, ("arrival", "generate")),
        ("workflow/approve", {"type": "qm_incoming_check"}, ("qm_incoming_check", "workflow")),
        ("sale-orders/verify", {"action": "verify"}, ("sale_order", "verify")),
        ("dispatches/verify", {"action": "unverify"}, ("dispatch", "unverify")),
        ("gl/vouchers/post", {}, ("gl", "post")),
        ("gl/vouchers/sign", {}, ("gl", "other")),
        ("archives/update", {"archive": "customer"}, ("archives", "update")),
        ("vouchers/position_clear", {"type": "other_out", "id": 1}, ("other_out", "position_clear")),
        ("arap/writeoff/auto", {}, ("arap", "writeoff")),
        ("arap/writeoff/cancel", {}, ("arap", "writeoff_cancel")),
        ("arap/voucher/delete", {}, ("arap", "voucher_delete")),
        ("arap/voucher/redo", {"flag": "AR", "type": "sale_invoice"}, ("arap", "voucher_redo")),
        ("arap/process/cancel", {}, ("arap", "other")),
        ("arap/process/voucher", {}, ("arap", "voucher")),
        ("arap/bad_debt", {"action": "occur"}, ("arap", "process")),
        ("notes/process", {}, ("notes", "process")),
        ("openings/post", {"action": "unpost"}, ("openings", "other")),
        ("openings/arap", {"action": "verify"}, ("openings", "verify")),
        ("periods/close", {"action": "reopen"}, ("periods", "open")),
        ("ia/post", {"action": "post"}, ("ia", "post")),
        ("ia/period_end", {"action": "run"}, ("ia", "close")),
        ("ia/period_end", {"action": "bogus"}, ("ia", "other")),
        ("ia/voucher", {"month": 9}, ("ia", "voucher")),
        ("ia/voucher/delete", {"pz_id": "2026IA0000000000001"}, ("ia", "other")),
    ],
)
def test_type_and_op(route: str, payload: dict, expected: tuple[str, str]) -> None:
    info = classify("co:" + route, {"acc": "801", "operator": "op001", **payload})
    assert info is not None
    assert (info.type, info.op) == expected
    assert (info.acc, info.operator) == ("801", "op001")


# 客户主数据专用写入（客户业务员、字段、地址、开票公司）各有自己的 op。
@pytest.mark.parametrize(
    ("route", "payload", "expected"),
    [
        ("archives/customer_person", {"code": "C900001", "person": "P900011"}, ("archives", "customer_person")),
        ("archives/customer_fields", {"code": "C900001", "fields": {}}, ("archives", "customer_fields")),
        ("archives/customer_address", {"code": "C900001", "address": "1"}, ("archives", "customer_address")),
        ("archives/customer_address_add", {"code": "C900001", "address": "2"}, ("archives", "customer_address_add")),
        (
            "archives/customer_address_delete",
            {"code": "C900001", "address": "2"},
            ("archives", "customer_address_delete"),
        ),
        (
            "archives/customer_invoice_company_add",
            {"code": "C900001:C900002"},
            ("archives", "customer_invoice_company_add"),
        ),
        (
            "archives/customer_invoice_company_delete",
            {"code": "C900001:C900002"},
            ("archives", "customer_invoice_company_delete"),
        ),
        ("archives/customer_invoice_company", {"code": "C900001:C900002"}, ("archives", "customer_invoice_company")),
        ("archives/person_salesperson", {"code": "P900011"}, ("archives", "person_salesperson")),
    ],
)
def test_customer_archive_ops(route: str, payload: dict, expected: tuple[str, str]) -> None:
    test_type_and_op(route, payload, expected)


# 第三波新写入各有自己的 op：放行 update 等不连带放行。
@pytest.mark.parametrize(
    ("route", "payload", "expected"),
    [
        ("ia/estimate_cost", {"lines": [{"inbound_line": 1, "unit_cost": 1}]}, ("ia", "estimate_cost")),
        ("gl/vouchers/compact", {"period": 9}, ("gl", "compact")),
        ("gl/options", {"items": {"bCashCode": True}}, ("gl", "options")),
    ],
)
def test_wave3_ops(route: str, payload: dict, expected: tuple[str, str]) -> None:
    test_type_and_op(route, payload, expected)


def test_fa_card_update_is_classified_under_fa_card() -> None:
    info = classify("co:archives/update", {"acc": "801", "operator": "op001", "archive": "fa_card"})
    assert info is not None
    assert (info.type, info.op) == ("fa_card", "update")


def test_person_operator_has_its_own_op() -> None:
    info = classify("co:archives/person_operator", {"acc": "801", "operator": "op001", "person": "P900011", "user": "op002"})
    assert info is not None
    assert (info.type, info.op) == ("archives", "person_operator")


# 单列 op 的单据路由：放行 update 不连带放行（表头修正、表头自定义项、已审核单据变更）。
@pytest.mark.parametrize(
    ("route", "payload", "expected"),
    [
        ("vouchers/head_fix", {"type": "dispatch", "id": 1}, ("dispatch", "head_fix")),
        ("vouchers/so_defines", {"type": "sale_order", "id": 1}, ("sale_order", "so_defines")),
        ("vouchers/tax_fix", {"type": "sale_invoice", "id": 1}, ("sale_invoice", "tax_fix")),
        ("vouchers/change", {"type": "purchase_order", "id": 1}, ("purchase_order", "change")),
    ],
)
def test_own_voucher_ops(route: str, payload: dict, expected: tuple[str, str]) -> None:
    test_type_and_op(route, payload, expected)


def test_lines_count_only_for_create_update_generate() -> None:
    lines = [{"a": 1}, {"a": 2}, {"a": 3}]
    assert classify("co:vouchers/create", {"type": "sale_order", "lines": lines}).lines == 3
    assert classify("co:vouchers/generate", {"type": "sale_out", "lines": lines}).lines == 3
    assert classify("co:vouchers/delete", {"type": "sale_order", "lines": lines}).lines == 0


def test_amount_sums_body_rows_for_closebill_types() -> None:
    payload = {
        "type": "ar_receipt",
        "head": {"iExchRate": "2"},
        "lines": [{"iAmt": "100.00"}, {"iamt_f": 10}, {"cMemo": "无金额"}],
    }
    assert classify("co:vouchers/create", payload).amount == Decimal("120.00")
    assert classify("co:vouchers/create", {**payload, "type": "sale_order"}).amount is None
    assert classify("co:vouchers/create", {"type": "ap_refund", "head": {}, "lines": [{"x": 1}]}).amount is None
    assert classify("co:vouchers/delete", {**payload, "id": 1}).amount is None


def _closebill(head: dict, *lines: dict) -> object:
    return classify("co:vouchers/create", {"type": "ar_receipt", "head": head, "lines": list(lines)})


def test_amount_parses_like_the_bridge_writer() -> None:
    # 桥 ArapReq 按 NumberStyles.Float 收指数写法，这里必须同样算进金额，否则可绕过 maxAmount。
    info = _closebill({}, {"iAmt": "6e6"})
    assert (info.amount, info.amount_bad) == (Decimal(6000000), False)
    info = _closebill({"iexchrate": "7.2e0"}, {"iAmt_f": "1000000"})
    assert (info.amount, info.amount_bad) == (Decimal("7200000.0"), False)
    info = _closebill({}, {"iamt": 6e6}, {"iamt": True})
    assert (info.amount, info.amount_bad) == (Decimal("6000001.0"), False)
    info = _closebill({}, {"iamt": "  "}, {"iamt_f": None})
    assert (info.amount, info.amount_bad) == (None, False)


@pytest.mark.parametrize(
    ("head", "row"),
    [
        ({}, {"iamt": "1,000"}),
        ({}, {"iamt": "1_000"}),
        ({}, {"iamt": "x"}),
        ({}, {"iamt": "NaN"}),
        ({}, {"iamt": "５"}),
        ({}, {"iamt": [1]}),
        ({}, {"iamt": 1, "iamt_f": "abc"}),
        ({"iExchRate": "7,2"}, {"iamt_f": 1}),
        ({"iExchRate": float("inf")}, {"iamt_f": 1}),
    ],
)
def test_unparseable_amount_or_rate_is_flagged(head: dict, row: dict) -> None:
    assert _closebill(head, row).amount_bad is True


@pytest.mark.parametrize(
    ("head", "row"),
    [
        # 只差大小写的重复键：写入方可能取另一个值，从严按超过上限处理。
        ({}, {"iAmt": "", "IAMT": "9000000"}),
        ({}, {"iAmt": "1", "IAMT": "1"}),
        ({}, {"iAmt_f": "100", "IAMT_F": "9000000"}),
        ({"iExchRate": "1", "IEXCHRATE": "900"}, {"iamt_f": "100"}),
        # 超出 .NET decimal 范围（桥解析失败或累加溢出）。
        ({}, {"iamt": "1e1000000"}),
        ({}, {"iamt": "-8e28"}),
        ({"iexchrate": "7e28"}, {"iamt_f": "10"}),
    ],
)
def test_ambiguous_or_overflowing_amount_is_flagged(head: dict, row: dict) -> None:
    info = _closebill(head, row)
    assert info.amount_bad is True


def test_amount_near_decimal_max_and_sum_overflow() -> None:
    info = _closebill({}, {"iamt": "7e28"})
    assert (info.amount, info.amount_bad) == (Decimal("7e28"), False)
    info = _closebill({}, {"iamt": "7e28"}, {"iamt": "7e28"})
    assert (info.amount, info.amount_bad) == (None, True)
    # 中途溢出即整笔不认（与桥逐行累加一致），后面的负数行拉不回来。
    info = _closebill({}, {"iamt": "7e28"}, {"iamt": "7e28"}, {"iamt": "-7e28"})
    assert (info.amount, info.amount_bad) == (None, True)


def test_update_with_foreign_only_line_is_flagged() -> None:
    # 修改不收汇率，写入方按单据已存的汇率折算：只给原币的行从严按超过上限处理。
    payload = {"type": "ap_payment", "lines": [{"iAmt": "100.50"}, {"iamt_f": 10}]}
    info = classify("co:vouchers/update", payload)
    assert (info.amount, info.amount_bad) == (Decimal("110.50"), True)
    info = classify("co:vouchers/create", payload)
    assert (info.amount, info.amount_bad) == (Decimal("110.50"), False)
    info = classify("co:vouchers/update", {"type": "ap_payment", "lines": [{"iAmt": "100.50", "iAmt_f": "14"}]})
    assert (info.amount, info.amount_bad) == (Decimal("100.50"), False)


# 固定资产变动单新增：与卡片新增、撤销同属 fa_card，op 单列 fa_change，放行卡片的 create、delete 不连带放行。
def test_fa_change_is_its_own_op_under_fa_card() -> None:
    info = classify("co:fa/changes/create", {"acc": "801", "operator": "op001", "card": "00001", "change_type": 1})
    assert info is not None
    assert (info.type, info.op) == ("fa_card", "fa_change")
