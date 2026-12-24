"""应收单单独制单（ar_bill_voucher）的登记和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest

from co.client.u8co_client import U8CoError
from co.e2e.casespec import ar_bill_voucher as m
from co.e2e.casespec import ops_run
from co.e2e.casespec.arap_ctl import OP as CTL_OP
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.tags import auto_tags
from co.e2e.tests import support
from co.e2e.tests.chain_fake import FakeU8, run_case, undone_in_reverse

_BAG = {"ar_master": "C900001|D901|P900001|1122|1002|1|6001"}
_EFFECTS = {
    "create ar_bill#1": {"ledger.bills": 1},
    "verify ar_bill#1": {"ledger.docs": 1, "ledger.balance": 100, "ledger.balance_fc": 100, "bill_open.fc": 100, "bill_open.home": 100},
    "voucher ar_bill#1": {"ledger.vouchered": 1, "ledger.gl_rows": 1},
}
_ROWS = ["R0|1122|100.00|0.00||0.00|0.00|0|C900001|摘要", "R0|6001|0.00|100.00||0.00|0.00|0||摘要"]
_PLAN = [{"account": "1122", "debit": 100, "credit": 0}, {"account": "6001", "debit": 0, "credit": 100}]


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Fake(FakeU8):
    """制单预演不写任何东西；已制单的应收单再制单 409（again 为真时放过，当作桥的缺陷）。"""

    def __init__(self, ready: str = "0|1|1|1|0|0", rows: list[str] | None = None, plan: list[dict] | None = None, again: bool = False) -> None:
        answers = [("iHxRule", ready), ("dbo.Ap_Vouch AS h", "R0|YS1"), ("COUNT(DISTINCT", "2|1|100|100|0|1|100|0"),
                   ("ORDER BY g.inid", "\nROW:".join(rows or _ROWS)), ("cPZid = N'", "0"), (" = 10", "0|0")]
        super().__init__(_EFFECTS, answers)
        self.plan, self.again = plan or _PLAN, again

    def call(self, route: str, fields: dict) -> dict:
        if route == "/v1/arap/voucher" and fields.get("dry_run"):
            return {"ok": True, "dry_run": True, "detail": {"voucher": {"lines": self.plan}}}
        if route == "/v1/arap/voucher" and any(name.startswith("voucher") for name, _ref in self.done) and not self.again:
            raise U8CoError(409, "state_mismatch", "凭证已生成，不能重复制单。")
        return super().call(route, fields)


class RegistryTests(unittest.TestCase):
    def test_registered_with_ops_and_tags(self) -> None:
        self.assertEqual(known_names().count(m.CASE_NAME), 1)
        spec = m.ar_bill_voucher_cases()[0]
        self.assertEqual(spec.steps[0].sql_name, CTL_OP)
        self.assertTrue(all(ops_run.has_op(step.sql_name) for step in spec.steps))
        self.assertTrue({"gl", "new:gl:转", "new:ar_bill"} <= auto_tags(spec))


class ReplayTests(unittest.TestCase):
    def test_single_bill_voucher_and_way_back(self) -> None:
        fake = _Fake()
        status, detail = run_case(m.ar_bill_voucher, fake, _BAG)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(fake.calls[:3], ["create ar_bill#1", "verify ar_bill#1", "voucher ar_bill#1"])
        self.assertTrue(undone_in_reverse(fake.calls), fake.calls)
        dropped = next(body for route, body in fake.bodies if route == "/v1/arap/voucher/delete")
        self.assertEqual({"type", "ids"} & set(dropped), set())

    def test_closed_month_stops_before_the_first_write(self) -> None:
        fake = _Fake(ready="1|1|1|1|0|0")
        self.assertEqual((run_case(m.ar_bill_voucher, fake, _BAG)[0], fake.calls), ("N/A", []))

    def test_other_entries_or_a_second_voucher_fail_after_cleanup(self) -> None:
        swapped = [{"account": "1122", "debit": 0, "credit": 100}, _PLAN[1]]
        for fake, needle in ((_Fake(plan=swapped), "预演的分录"), (_Fake(rows=[_ROWS[0], _ROWS[0]]), "的分录应为"), (_Fake(again=True), "再制单")):
            status, detail = run_case(m.ar_bill_voucher, fake, _BAG)
            self.assertEqual(status, "FAIL")
            self.assertIn(needle, detail)
            self.assertIn("undo create ar_bill#1", fake.calls)


if __name__ == "__main__":
    unittest.main()
