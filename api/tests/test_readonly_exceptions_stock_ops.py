"""只读例外 type=vouchers 的库存部分（readonly_voucher_ops）：其他出库单新增（create + other_out）、审核与弃审
（verify + other_out），销售出库单参照退货单生单（generate_return + sale_out，路径 vouchers/generate，source_type 必须写
sale_return）。各项互不连带；generate + sale_out 仍不放行参照退货单，generate_return 不放行省略来源或参照发货单。
与桥 ReadOnlyVoucherOpsStockSelfTest 同一组用例。不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.test_readonly_exceptions import _ITEM, _RO, _exits
from u8co_api.readonly_exceptions import allows, parse_exceptions
from u8co_api.readonly_voucher_ops import VOUCHER_OPS, voucher_route

_BASE = {**_ITEM, "type": "vouchers"}
_WHO = {"acc": "803", "operator": "op009"}
_GEN = "co:vouchers/generate"


def _rule(op: str, voucher: str | None) -> tuple:
    item = {**_BASE, "op": op}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(voucher: str, **extra) -> dict:
    return {**_WHO, "type": voucher, **extra}


def test_registry_rows() -> None:
    row = VOUCHER_OPS["generate_return"]
    assert (row.kinds, row.ops, row.fixed, row.route) == (("sale_out",), ("generate",), False, "generate")
    assert row.source_of("sale_out") == "sale_return"
    assert voucher_route("generate_return") == _GEN
    assert "other_out" in VOUCHER_OPS["create"].kinds
    assert "other_out" in VOUCHER_OPS["verify"].kinds


@pytest.mark.parametrize(("op", "voucher"), (("generate_return", "dispatch"), ("delete", "other_out"), ("update", "other_out")))
def test_unregistered_pairs_stop_the_process(op: str, voucher: str) -> None:
    _exits(json.dumps([{**_BASE, "op": op, "voucher": voucher}]), _RO, "只能是")


def test_create_other_out() -> None:
    rules = _rule("create", "other_out")
    assert allows(rules, "co:vouchers/create", _ask("other_out")) is True
    assert allows(rules, "co:vouchers/create", _ask("other_out", dry_run=True)) is True
    for other in ("sale_order", "other_in", "Other_Out"):
        assert allows(rules, "co:vouchers/create", _ask(other)) is False, other
    assert allows(rules, "co:vouchers/verify", _ask("other_out", action="verify")) is False
    assert allows(_rule("create", "sale_order"), "co:vouchers/create", _ask("other_out")) is False


def test_verify_other_out() -> None:
    rules = _rule("verify", "other_out")
    for action in ("verify", "unverify"):
        assert allows(rules, "co:vouchers/verify", _ask("other_out", action=action)) is True
    assert allows(rules, "co:vouchers/verify", _ask("sale_out", action="verify")) is False
    assert allows(rules, "co:vouchers/create", _ask("other_out")) is False
    assert allows(_rule("verify", "sale_out"), "co:vouchers/verify", _ask("other_out", action="verify")) is False


def test_generate_return_needs_the_sale_return_source() -> None:
    rules = _rule("generate_return", "sale_out")
    assert allows(rules, _GEN, _ask("sale_out", source_type="sale_return")) is True
    assert allows(rules, _GEN, _ask("sale_out", source_type="sale_return", dry_run=True)) is True
    for source in ("dispatch", "Sale_Return", "", None):
        assert allows(rules, _GEN, _ask("sale_out", source_type=source)) is False, source
    assert allows(rules, _GEN, _ask("sale_out")) is False
    assert allows(rules, _GEN, _ask("dispatch", source_type="sale_return")) is False
    assert allows(rules, "co:vouchers/generate_return", _ask("sale_out", source_type="sale_return")) is False


def test_plain_generate_still_refuses_the_return_source() -> None:
    rules = _rule("generate", "sale_out")
    assert allows(rules, _GEN, _ask("sale_out")) is True
    assert allows(rules, _GEN, _ask("sale_out", source_type="sale_return")) is False
