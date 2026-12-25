"""参照生单与红字单据带序列号用例（stock_serials_gen）：登记、标识符校验。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.catalog import build_cases
from co.e2e.casespec.ops_run import has_op


class StockSerialsGenTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual([case.name for case in build_cases({})].count("stock-serials-gen"), 1)
        self.assertTrue(has_op("stock_serials_gen"))

    def test_pass_note_reaches_report(self) -> None:
        cases = {case.name: case for case in build_cases({})}
        for name in ("stock-serials-gen", "stock-serials-update"):
            self.assertTrue(cases[name].observe, name)

    def test_identifiers_checked(self) -> None:
        for call in (lambda: q.set_sn_option_sql("x'"), lambda: q.set_wh_flag_sql("W01", "2"), lambda: q.wh_flag_sql("a';--"),
                     lambda: q.request_line_sql("1 or 1=1"),
                     lambda: q.checker_sql("a'"), lambda: q.dispatch_line_sql(1, "1 or 1=1")):  # type: ignore[arg-type]
            with self.assertRaises(ValueError):
                call()


if __name__ == "__main__":
    unittest.main()
