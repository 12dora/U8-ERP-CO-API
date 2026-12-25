"""保质期出库用例（shelf_out）的登记与只读 SQL。"""

import unittest

from co.e2e.casespec.shelf_out import SHELF_OPS, shelf_cases
from co.e2e.casespec.shelf_out_sql import line_rows_sql
from co.e2e.casespec.shelf_stock import span


class ShelfCasesTest(unittest.TestCase):
    def test_every_case_has_an_operation(self):
        cases = shelf_cases()
        self.assertEqual(4, len(cases))
        for case in cases:
            self.assertIn(case.steps[0].sql_name, SHELF_OPS)

    def test_line_columns_differ_by_document(self):
        self.assertIn("dMDate", line_rows_sql("dispatch", 1, "0001"))
        self.assertIn("DLID = 1", line_rows_sql("dispatch", 1, "0001"))
        self.assertIn("cTVBatch", line_rows_sql("transfer", 1, "0001"))
        self.assertIn("dDisDate", line_rows_sql("position_adjust", 1, "0001"))
        self.assertIn("cBatch", line_rows_sql("material_out", 1, "0001"))

    def test_dates_match_the_shelf_days(self):
        self.assertEqual(("2026-01-01", "2026-01-31"), span("2026-01-02", 1))


if __name__ == "__main__":
    unittest.main()
