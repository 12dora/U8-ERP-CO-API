"""只读例外登记表：销售出库单删除（delete + sale_out）只放行登记的那一对（含预演），不连带修改、审核、生单，
发货单删除与出库单的修改、审核规则也不放行出库单删除。假桥，不访问网络。"""

from __future__ import annotations

from tests.test_readonly_exceptions_voucher_ops import _ask, _rule
from u8co_api.readonly_exceptions import allows


def test_sale_out_delete_rule_covers_only_its_own_pair() -> None:
    rules = _rule("delete", "sale_out")
    assert allows(rules, "co:vouchers/delete", _ask("sale_out")) is True
    assert allows(rules, "co:vouchers/delete", _ask("sale_out", dry_run=True)) is True
    for other in ("sale_invoice", "dispatch", "sale_order", "Sale_Out"):
        assert allows(rules, "co:vouchers/delete", _ask(other)) is False, other
    # 删除规则不连带放行同一单据的修改、审核、生单。
    assert allows(rules, "co:vouchers/update", _ask("sale_out")) is False
    assert allows(rules, "co:vouchers/verify", _ask("sale_out", action="unverify")) is False
    assert allows(rules, "co:vouchers/generate", _ask("sale_out")) is False
    # 发货单、销售订单删除规则不放行销售出库单删除，出库单的修改、审核规则也不放行删除。
    assert allows(_rule("delete", "dispatch"), "co:vouchers/delete", _ask("sale_out")) is False
    assert allows(_rule("delete", "sale_order"), "co:vouchers/delete", _ask("sale_out")) is False
    assert allows(_rule("update", "sale_out"), "co:vouchers/delete", _ask("sale_out")) is False
    assert allows(_rule("verify", "sale_out"), "co:vouchers/delete", _ask("sale_out")) is False
