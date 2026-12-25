"""不合格品单据用例（stock_scrap）的登记、SQL 守卫和数量核对。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_scrap as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.casespec.stock_scrap_sql import check_option_set_sql, option_value, stock_sql, stock_scrap_samples
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_ROW = "7|8|不合格品|不合格品|202|0|I0001|B1|2.000000|0||"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class StockScrapTests(unittest.TestCase):
    def test_registered(self) -> None:
        cases = {case.name: case for case in m.stock_scrap_cases()}
        self.assertEqual({name.replace("-", "_") for name in cases}, set(m.STOCK_SCRAP_OPS))
        for name, case in cases.items():
            self.assertIn(name, known_names())
            self.assertTrue(ops_run.has_op(name.replace("-", "_")))
            self.assertEqual(case.exclusive, name.endswith("check-on"))

    def test_samples_pass_the_sql_guard(self) -> None:
        for name, query in stock_scrap_samples():
            self.assertFalse(sql_block_reason(query), name)

    def test_bad_values_are_refused(self) -> None:
        with self.assertRaises(ValueError):
            check_option_set_sql("x" * 201, "False")
        with self.assertRaises(ValueError):
            stock_sql("W01'", "I0001")

    def test_option_is_restored_exactly(self) -> None:
        for raw, value in (("NULL", None), ("", ""), (" 0 ".encode("utf-16-le").hex(), " 0 ")):
            self.assertEqual(option_value(raw), value)
            before, sent = "1|" + raw, []

            def cell(query: str, row: str = before, log: list = sent) -> str:
                log.append(query)
                return row

            self.assertEqual(m._restore(SimpleNamespace(cell=cell), before), "")
            self.assertEqual(sent[0], check_option_set_sql(value, "True"))
        self.assertIn("SET cValue = NULL", check_option_set_sql(None, "True"))
        self.assertIn("cValue IS NULL", check_option_set_sql("True", None))
        self.assertIn("应改回", m._restore(SimpleNamespace(cell=lambda _sql: "1|"), "1|NULL"))

    def test_stock_change(self) -> None:
        old = (Decimal(5), Decimal(0), Decimal(0))
        run = SimpleNamespace(cell=lambda _sql: "5.000000|2.000000|2.000000")
        m._moved(run, ("W01", "I0001"), old, (0, 2, 2), "审核")
        with self.assertRaises(_Fail):
            m._moved(run, ("W01", "I0001"), old, (0, 2, 1), "审核")

    def test_generated_must_match(self) -> None:
        run = SimpleNamespace(cells=lambda _sql: [_ROW])
        payload = {"generated": [{"type": "other_out", "id": 7}]}
        self.assertEqual(m._made(run, 1, payload, [("I0001", "B1", 2)])[0][0], "7")
        for answer, want in ((payload, [("I0001", "B1", 3)]), ({}, [("I0001", "B1", 2)])):
            with self.assertRaises(_Fail):
                m._made(run, 1, answer, want)


if __name__ == "__main__":
    unittest.main()
