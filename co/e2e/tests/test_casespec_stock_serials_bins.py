"""同时带序列号和货位的单据用例（stock_serials_bins）：登记、标识符校验。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import stock_serials_bins_sql as b
from co.e2e.casespec.catalog import build_cases
from co.e2e.casespec.ops_run import has_op


class StockSerialsBinsTests(unittest.TestCase):
    def test_registered(self) -> None:
        cases = [case for case in build_cases({}) if case.name == "stock-serials-bins"]
        self.assertEqual(len(cases), 1)
        self.assertTrue(cases[0].observe)
        self.assertTrue(has_op("stock_serials_bins"))

    def test_identifiers_checked(self) -> None:
        for call in (lambda: b.stock_sql("a'", "9195001"), lambda: b.set_bin_sql("W01", "9195001", "P'", 0), lambda: b.doc_sql("12", 1),
                     lambda: b.ordered_sql("1 or 1=1"), lambda: b.dispatched_sql("x")):
            with self.assertRaises(ValueError):
                call()


if __name__ == "__main__":
    unittest.main()
