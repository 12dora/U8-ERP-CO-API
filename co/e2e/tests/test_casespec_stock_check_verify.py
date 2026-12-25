"""盘点单审核用例（stock_check_verify）的登记和生成单核对。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_check_verify as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("stock-check-verify", "stock-check-verify-batch", "stock-check-verify-dry")
_PICK = SimpleNamespace(items=(("I0001", "B1"), ("I0002", "")))


def _run(cells: list[str]) -> SimpleNamespace:
    return SimpleNamespace(cells=lambda _sql: cells)


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class StockCheckVerifyTests(unittest.TestCase):
    def test_registered(self) -> None:
        for name in _NAMES:
            self.assertIn(name, known_names())
            self.assertTrue(ops_run.has_op(name.replace("-", "_")))

    def test_sql_is_read_only(self) -> None:
        for name, query in m.stock_check_verify_samples():
            self.assertFalse(sql_block_reason(query), name)

    def test_expected_rows(self) -> None:
        gain = ("other_in", "盘盈入库", "I0001", "B1", Decimal(2))
        loss = ("other_out", "盘亏出库", "I0002", "", Decimal(1))
        self.assertEqual(m._expected(_PICK, (2, -1)), [gain, loss])
        self.assertEqual(m._expected(_PICK, (0,)), [])

    def test_generated_must_match(self) -> None:
        want = m._expected(_PICK, (2,))
        cells = ["other_in|7|盘点|盘盈入库||I0001|B1|2.000000"]
        m._check_made(_run(cells), 1, {"generated": [{"type": "other_in", "id": 7}]}, want)
        with self.assertRaises(_Fail):
            m._check_made(_run(cells), 1, {"generated": []}, want)
        with self.assertRaises(_Fail):
            m._check_made(_run([]), 1, {}, want)


if __name__ == "__main__":
    unittest.main()
