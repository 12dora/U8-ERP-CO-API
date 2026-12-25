"""序列号用例（stock_serials）：登记、挑单 SQL 只读且不改账套、标识符校验。"""

from __future__ import annotations

import unittest

from co.e2e.casespec.catalog import build_cases
from co.e2e.casespec.ops_run import has_op
from co.e2e.casespec.stock_serials_sql import safe_prefix, serial_pick_sql, sn_detail_sql, sn_states_sql


class StockSerialsTests(unittest.TestCase):
    def test_registered(self) -> None:
        names = [case.name for case in build_cases({})]
        self.assertEqual(names.count("stock-serials"), 1)
        self.assertTrue(has_op("stock_serials"))

    def test_pick_needs_option_and_serial_inventory(self) -> None:
        sql = serial_pick_sql()
        self.assertIn("bEnableSNManage", sql)
        self.assertIn("ISNULL(i.bSerial, 0) = 1", sql)
        for word in ("UPDATE ", "INSERT ", "DELETE "):
            self.assertNotIn(word, sql.upper())

    def test_identifiers_checked(self) -> None:
        with self.assertRaises(ValueError):
            safe_prefix("x';--")
        with self.assertRaises(ValueError):
            sn_detail_sql("ST_SNState", "1")
        with self.assertRaises(ValueError):
            sn_detail_sql("ST_SNDetail_OtherIN", "1 or 1=1")
        self.assertIn("LIKE N'E2ESN-AB12%'", sn_states_sql("I0001", "E2ESN-AB12"))


if __name__ == "__main__":
    unittest.main()
