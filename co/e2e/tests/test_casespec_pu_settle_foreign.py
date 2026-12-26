"""采购手工结算外币用例（pu_settle_foreign）的登记、SQL 形状和快照比对。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import ops_run
from co.e2e.casespec import pu_settle_foreign as fx
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.pu_settle_foreign_sql import divide_sql, pu_settle_foreign_samples, snapshot_sql
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_IDS = {"pin": 1, "rd": 2, "pbv": 3, "bs": 4}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class RegistrationTests(unittest.TestCase):
    def test_registered_once(self) -> None:
        specs = fx.pu_settle_foreign_cases()
        self.assertEqual(len(specs), 4)
        for spec in specs:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
            self.assertTrue({"new:purchase_settle", "new:purchase_invoice", "opening:pu"} <= auto_tags(spec))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in pu_settle_foreign_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("1 = 0", snapshot_sql(_IDS, []))
        self.assertIn("PSVID IN (7, 8)", snapshot_sql(_IDS, [7, 8]))
        with self.assertRaises(ValueError):
            divide_sql(_IDS, "USD'; --", (1.0, 1.0), True)


class CompareTests(unittest.TestCase):
    def test_diff_and_restore(self) -> None:
        before = {("rd", "1", "iprice"): "10.00", ("rd", "1", "cmemo"): "a"}
        after = {("rd", "1", "iprice"): "10.00", ("rd", "1", "isquantity"): "0.0000"}
        self.assertIn("rd[1].cmemo", fx._diff(before, after))
        fx._restored(before, after, "x")
        with self.assertRaises(_Fail):
            fx._restored(before, {("rd", "1", "iprice"): "11.00"}, "x")
        with self.assertRaises(_Fail):
            fx._restored(before, after | {("rd", "1", "dsdate"): "2026-01-01T00:00:00"}, "x")

    def test_total_sums_settle_lines(self) -> None:
        snap = {("svs", "1", "isvprice"): "1.50", ("svs", "2", "isvprice"): "2.00", ("rd", "1", "isvprice"): "9"}
        self.assertEqual(str(fx._total(snap, "isvprice")), "3.50")


if __name__ == "__main__":
    unittest.main()
