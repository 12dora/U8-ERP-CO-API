"""撤回销售发票用例（sale-invoice-withdraw、sale-invoice-delete-ar-reject）的登记、步骤顺序、标签和补偿。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec.arap_verify import ar_audit_compensate
from co.e2e.casespec.assertutil import EITHER
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.runner import _CLEANUP
from co.e2e.casespec.sale_invoice_withdraw import SIW_CLEANUP, siw_cases
from co.e2e.casespec.tags import auto_tags, bind_tags

_NAMES = ("sale-invoice-withdraw", "sale-invoice-delete-ar-reject")
_DELETE = "/v1/vouchers/delete"


class SaleInvoiceWithdrawTests(unittest.TestCase):
    def test_names_registered_once(self) -> None:
        names = known_names()
        self.assertEqual(tuple(spec.name for spec in siw_cases()), _NAMES)
        for name in _NAMES:
            self.assertEqual(names.count(name), 1, name)

    def test_withdraw_steps_in_order(self) -> None:
        spec = siw_cases()[0]
        self.assertEqual(spec.needs, ("arv_inv", "arv_inv_line"))
        calls = [step for step in spec.steps if step.kind == "call"]
        got = [(step.route, dict(step.fields).get("action", ""), step.status, step.code) for step in calls]
        self.assertEqual(
            got,
            [
                ("/v1/vouchers/verify", "verify", 200, ""),
                (_DELETE, "", 409, "state_mismatch"),
                ("/v1/vouchers/verify", "arap_verify", 200, ""),
                (_DELETE, "", 409, "state_mismatch"),
                ("/v1/vouchers/verify", "arap_unverify", 200, ""),
                ("/v1/vouchers/verify", "unverify", 200, ""),
                (_DELETE, "", EITHER, "200|409:state_mismatch"),
            ],
        )
        self.assertTrue(all(step.id_from == "bag:aud_inv" for step in calls))
        self.assertIn("arv_inv_gen", [step.sql_name for step in spec.steps if step.kind == "apply"])

    def test_tags_share_the_ar_audit_pick(self) -> None:
        spec = siw_cases()[0]
        self.assertIn("src:dispatch:arv_inv", spec.tags)
        self.assertIn("src:dispatch:55", bind_tags(spec, {"arv_inv": "55", "arv_inv_line": "56"}))
        self.assertIn("new:sale_invoice", auto_tags(spec))

    def test_ar_reject_only_deletes_the_picked_invoice(self) -> None:
        spec = siw_cases()[1]
        self.assertEqual(spec.needs, ("sale_invoice_ar",))
        (step,) = spec.steps
        self.assertEqual((step.route, step.status, step.code), (_DELETE, EITHER, "409:state_mismatch|409:workflow_enabled"))
        self.assertEqual(dict(step.fields)["type"], "sale_invoice")

    def test_cleanup_reuses_the_ar_audit_compensation(self) -> None:
        self.assertIs(SIW_CLEANUP["sale-invoice-withdraw"], ar_audit_compensate)
        self.assertIs(_CLEANUP["sale-invoice-withdraw"], ar_audit_compensate)
        self.assertNotIn("sale-invoice-delete-ar-reject", _CLEANUP)


if __name__ == "__main__":
    unittest.main()
