"""只读例外登记表：销售出库单参照发货单生单、修改、审核，发货单修改，各自只放行登记的那一对（不连带变更、审核、删除）。
假桥，不访问网络。"""

from __future__ import annotations

from tests.test_readonly_exceptions_voucher_ops import _ask, _rule
from u8co_api.readonly_exceptions import allows


def test_sale_out_generate_needs_the_dispatch_source() -> None:
    rules = _rule("generate", "sale_out")
    assert allows(rules, "co:vouchers/generate", _ask("sale_out")) is True
    assert allows(rules, "co:vouchers/generate", _ask("sale_out", source_type="dispatch")) is True
    # 参照退货单的红字出库、别的来源、大小写不同都不放行；不连带放行发货单、发票的生单，反之亦然。
    for source in ("sale_return", "sale_order", "Dispatch", "", None):
        payload = _ask("sale_out", source_type=source)
        assert allows(rules, "co:vouchers/generate", payload) is False, source
    assert allows(rules, "co:vouchers/generate", _ask("dispatch")) is False
    assert allows(rules, "co:vouchers/generate", _ask("sale_invoice", source_type="dispatch")) is False
    assert allows(_rule("generate", "sale_invoice"), "co:vouchers/generate", _ask("sale_out")) is False


def test_update_opens_only_the_listed_voucher() -> None:
    dispatch = _rule("update", "dispatch")
    assert allows(dispatch, "co:vouchers/update", _ask("dispatch", head={"chdefine1": "文本A"})) is True
    for other in ("sale_order", "sale_invoice", "sale_return", "Dispatch"):
        assert allows(dispatch, "co:vouchers/update", _ask(other)) is False, other
    assert allows(_rule("update", "sale_order"), "co:vouchers/update", _ask("dispatch")) is False
    # 修改规则不连带放行变更、审核、删除。
    for path, extra in (("change", {}), ("verify", {"action": "verify"}), ("delete", {})):
        assert allows(dispatch, "co:vouchers/" + path, _ask("dispatch", **extra)) is False, path


def test_sale_out_update_opens_only_sale_out_update() -> None:
    rules = _rule("update", "sale_out")
    head = {"chdefine5": 1234.5, "chdefine6": 10, "chdefine7": 2468.5, "chdefine8": 1220}
    assert allows(rules, "co:vouchers/update", _ask("sale_out", head=head)) is True
    assert allows(rules, "co:vouchers/update", _ask("sale_out", head=head, dry_run=True)) is True
    for other in ("dispatch", "sale_order", "Sale_Out", "purchase_in"):
        assert allows(rules, "co:vouchers/update", _ask(other)) is False, other
    # 不连带放行审核、生单、删除；发货单的修改规则不连带放行销售出库单。
    for path, extra in (("verify", {"action": "verify"}), ("generate", {}), ("delete", {})):
        assert allows(rules, "co:vouchers/" + path, _ask("sale_out", **extra)) is False, path
    assert allows(_rule("update", "dispatch"), "co:vouchers/update", _ask("sale_out", head=head)) is False


def test_sale_out_verify_covers_unverify_only() -> None:
    rules = _rule("verify", "sale_out")
    for action in ("verify", "unverify"):
        assert allows(rules, "co:vouchers/verify", _ask("sale_out", action=action)) is True, action
        assert allows(rules, "co:vouchers/verify", _ask("sale_out", action=action, dry_run=True)) is True, action
    for action in ("arap_verify", "arap_unverify", "Verify", "", None):
        assert allows(rules, "co:vouchers/verify", _ask("sale_out", action=action)) is False, action
    assert allows(rules, "co:vouchers/verify", _ask("dispatch", action="verify")) is False
    assert allows(rules, "co:vouchers/update", _ask("sale_out")) is False
    assert allows(_rule("verify", "dispatch"), "co:vouchers/verify", _ask("sale_out", action="verify")) is False
