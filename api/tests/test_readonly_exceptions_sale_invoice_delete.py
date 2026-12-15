"""只读例外登记表：销售发票删除（delete + sale_invoice）只放行登记的那一对（含预演），不连带复核 / 弃复、应收审核、
生单、修改；复核、应收审核、生单的规则也不放行发票删除，其它单据的删除规则同样不放行。假桥，不访问网络。"""

from __future__ import annotations

from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import _login
from tests.test_readonly_exceptions import _gated, _refused
from tests.test_readonly_exceptions_voucher_ops import _ask, _rule
from u8co_api.readonly_exceptions import allows

_DELETE = "co:vouchers/delete"


def test_sale_invoice_delete_rule_covers_only_its_own_pair() -> None:
    rules = _rule("delete", "sale_invoice")
    assert allows(rules, _DELETE, _ask("sale_invoice")) is True
    assert allows(rules, _DELETE, _ask("sale_invoice", dry_run=True)) is True
    for other in ("sale_out", "dispatch", "sale_order", "purchase_invoice", "Sale_Invoice"):
        assert allows(rules, _DELETE, _ask(other)) is False, other
    # 删除规则不连带放行同一单据的复核 / 弃复、应收审核、生单、修改。
    for action in ("verify", "unverify", "arap_verify", "arap_unverify"):
        assert allows(rules, "co:vouchers/verify", _ask("sale_invoice", action=action)) is False, action
    assert allows(rules, "co:vouchers/generate", _ask("sale_invoice")) is False
    assert allows(rules, "co:vouchers/update", _ask("sale_invoice")) is False


def test_other_rules_do_not_open_sale_invoice_delete() -> None:
    for op in ("verify", "arap_verify", "generate", "tax_fix"):
        assert allows(_rule(op, "sale_invoice"), _DELETE, _ask("sale_invoice")) is False, op
    for kind in ("sale_order", "dispatch", "sale_out"):
        assert allows(_rule("delete", kind), _DELETE, _ask("sale_invoice")) is False, kind


def test_sale_invoice_delete_over_http() -> None:
    fake = DryBridge()
    client = _gated(fake, read_only_exceptions=_rule("delete", "sale_invoice") + _rule("verify", "sale_invoice"))
    body = _login(operator="op009", type="sale_invoice", id=1)
    ok = client.post("/v1/co/vouchers/delete", json=body)
    assert ok.status_code == 200, ok.text
    dry = client.post("/v1/co/vouchers/delete", json={**body, "dry_run": True})
    assert dry.status_code == 200, dry.text
    # 撤回发票的顺序：弃复走 verify 规则，删除走 delete 规则；应收弃审两条都不放行，须单独配 arap_unverify 规则。
    unverify = client.post("/v1/co/vouchers/verify", json={**body, "action": "unverify"})
    assert unverify.status_code == 200, unverify.text
    _refused(client.post("/v1/co/vouchers/verify", json={**body, "action": "arap_unverify"}))
    _refused(client.post("/v1/co/vouchers/delete", json={**body, "operator": "op001"}))
    _refused(client.post("/v1/co/vouchers/delete", json=_login(operator="op009", type="sale_out", id=1)))
    assert [call[0] for call in fake.calls] == ["/v1/vouchers/delete", "/v1/vouchers/delete", "/v1/vouchers/verify"]
    # 单独配 arap_unverify 规则才放行应收弃审，且仍不连带放行删除。
    unv_rules = _rule("arap_unverify", "sale_invoice")
    assert allows(unv_rules, "co:vouchers/verify", _ask("sale_invoice", action="arap_unverify")) is True
    assert allows(unv_rules, _DELETE, _ask("sale_invoice")) is False
