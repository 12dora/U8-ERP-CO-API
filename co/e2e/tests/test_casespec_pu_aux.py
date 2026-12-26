"""件数、自由项与多来源退货用例（pu_aux）的登记、分片、映射和 SQL 形状。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import ROUND_HALF_UP, Decimal

from co.e2e.casespec import ops_run
from co.e2e.casespec import pu_aux as pa
from co.e2e.casespec import pu_aux_sql as q
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("purchase-aux-chain", "purchase-aux-free", "purchase-aux-rounding", "purchase-qty-rounding", "purchase-red-multi-source")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class PuAuxTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual(tuple(one.name for one in pa.pu_aux_cases()), _NAMES)
        for spec in pa.pu_aux_cases():
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_source_files_select_the_cases(self) -> None:
        for path in ("PuSrcUnit.cs", "PuRet.cs", "PuMoves.cs", "PuMovesPlan.cs", "PuFieldsFloat.cs", "GenSourceTargets.cs"):
            picked = select_changed(["co/bridge/src/" + path], list(_NAMES))
            self.assertEqual(set(picked), set(_NAMES), path)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in q.pu_aux_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            q.row_sql(1, "ID", 1)
        with self.assertRaises(ValueError):
            q.arr_sums_sql(0)

    def test_qty_plan_for_any_digits(self) -> None:
        for digits in range(6):
            with self.subTest(digits=digits):
                plan = pa.qty_plan(digits)
                unit = Decimal(1).scaleb(-digits)
                for numbers in plan.values():
                    self.assertTrue(all(0 < n == n.quantize(Decimal("0.000001")) for n in numbers))
                    self.assertTrue(all(n.quantize(unit, ROUND_HALF_UP) <= pa.QTY_ARRIVED - pa.QTY_STOCKED for n in numbers))
                reject = plan["arrival_reject"]
                self.assertEqual(reject, sorted(set(reject), reverse=True))


if __name__ == "__main__":
    unittest.main()
