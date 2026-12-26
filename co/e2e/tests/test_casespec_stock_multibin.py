"""一行多货位用例（stock_multibin、stock_multibin_kinds）的登记和 SQL 形状。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_multibin as sm
from co.e2e.casespec import stock_multibin_kinds as sk
from co.e2e.casespec import stock_multibin_sources as ss
from co.e2e.casespec import stock_multibin_sql as sq
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_positions_edit_sql import pos_line_ids_sql, two_bins_pick_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("stock-multibin-in", "stock-multibin-out", "stock-multibin-bad-400", "stock-multibin-kinds",
          "stock-multibin-sources")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class StockMultibinTests(unittest.TestCase):
    def test_registered(self) -> None:
        cases = sm.stock_multibin_cases() + sk.stock_multibin_kinds_cases() + ss.stock_multibin_sources_cases()
        ops = {**sm.STOCK_MULTIBIN_OPS, **sk.STOCK_MULTIBIN_KINDS_OPS, **ss.STOCK_MULTIBIN_SOURCES_OPS}
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        self.assertEqual({spec.steps[0].sql_name for spec in cases}, set(ops))
        self.assertLessEqual(set(_NAMES), set(known_names()))
        self.assertTrue(all(ops_run.has_op(name) for name in ops))
        self.assertTrue(all("stock" in spec.tags for spec in cases))

    def test_sql_is_read_only(self) -> None:
        for name, query in sq.stock_multibin_samples():
            with self.subTest(name):
                self.assertFalse(sql_block_reason(query))

    def test_two_bins_pick_takes_two_positions_without_pairing_all(self) -> None:
        query = two_bins_pick_sql()
        self.assertEqual(query.count("CROSS APPLY (SELECT TOP (1)"), 2)
        self.assertNotIn("JOIN dbo.Position", query)

    def test_every_kind_has_tables(self) -> None:
        for vt in sm._KIND:
            with self.subTest(vt):
                self.assertIn(f"rdrecords{vt}", pos_line_ids_sql(vt, 1).lower())
                self.assertIn(f"N'{vt}'", sq.bins_sql(vt, 1, 2))

    def test_unknown_kind_is_refused(self) -> None:
        with self.assertRaises(ValueError):
            sq.bins_sql("12", 1, 2)


if __name__ == "__main__":
    unittest.main()
