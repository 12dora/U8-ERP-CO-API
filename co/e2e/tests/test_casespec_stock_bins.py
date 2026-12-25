"""行上货位用例（stock_bins）的登记、SQL 形状和货位核对。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_bins as sb
from co.e2e.casespec import stock_bins_sql as sq
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("transfer-positions", "transfer-positions-later", "transfer-positions-request", "transfer-expiry-made",
          "assem-positions", "stock-check-positions")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class StockBinsTests(unittest.TestCase):
    def test_registered(self) -> None:
        cases = sb.stock_bins_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        self.assertEqual({spec.steps[0].sql_name for spec in cases}, set(sb.STOCK_BINS_OPS))
        self.assertLessEqual(set(_NAMES), set(known_names()))
        self.assertTrue(all(ops_run.has_op(name) for name in sb.STOCK_BINS_OPS))
        self.assertTrue(all("stock" in spec.tags for spec in cases))

    def test_sql_is_read_only(self) -> None:
        for name, query in sq.stock_bins_samples():
            with self.subTest(name):
                self.assertFalse(sql_block_reason(query))

    def test_sql_rejects_unknown_names(self) -> None:
        with self.assertRaises(ValueError):
            sq.line_cols_sql("transfer", 1, "cMaker")
        with self.assertRaises(ValueError):
            sq.line_ids_sql("sale_out", 1)

    def test_sums_are_relative_to_the_start(self) -> None:
        cells = iter(("5", "0", "4", "1", "4", "1"))
        sums = sb._Sums(SimpleNamespace(cell=lambda _q: next(cells)), "I0001", ("W01", "P01"), ("W02", "P02"))
        sums.check("审核后", -1, 1)
        with self.assertRaises(_Fail):
            sums.check("删除后", 0, 0)

    def test_check_book_and_loss(self) -> None:
        run = SimpleNamespace(cell=lambda _q: "P01|3.0000|0|0")
        sb._book(run, 7, "P01", Decimal(3))
        with self.assertRaises(_Fail):
            sb._book(run, 7, "P01", Decimal(4))


if __name__ == "__main__":
    unittest.main()
