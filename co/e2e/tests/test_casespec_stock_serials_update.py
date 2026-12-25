"""修改单据时的序列号用例（stock_serials_update）：登记、备注 SQL 的标识符校验。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.catalog import build_cases
from co.e2e.casespec.ops_run import has_op


class StockSerialsUpdateTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual([case.name for case in build_cases({})].count("stock-serials-update"), 1)
        self.assertTrue(has_op("stock_serials_update"))

    def test_identifiers_checked(self) -> None:
        for call in (lambda: q.memo_sql("08", 1, "x'"), lambda: q.set_memo_sql("08", 1, "SN1", "a'b"),
                     lambda: q.set_memo_sql("08", "1 or 1=1", "SN1", "a")):  # type: ignore[arg-type]
            with self.assertRaises(ValueError):
                call()
        self.assertIn("WHERE iVouchID = 7 AND cInvSN = N'SN1'", q.set_memo_sql("08", 7, "SN1", "备注"))


if __name__ == "__main__":
    unittest.main()
