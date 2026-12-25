"""多计量单位来源带出用例（unit_source）：登记、SQL 守卫与注入、逐行核对。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import unit_source as us
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.casespec.unit_source_sql import (
    line_sql,
    pick_unit_sql,
    requisition_num_sql,
    unit_source_samples,
)
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("purchase-unit-fixed", "purchase-unit-float", "sale-unit-float", "purchase-in-check-unit",
          "product-in-check-unit")


def _run(*cells: str) -> mock.Mock:
    return mock.patch.object(us, "rows", return_value=[cell.split("|") for cell in cells])


class UnitSourceTests(unittest.TestCase):
    def test_registered(self) -> None:
        for name in _NAMES:
            self.assertIn(name, known_names())
            self.assertIn(name.replace("-", "_"), ops_run._ops())

    def test_sql_passes_guard(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        names = {name for name, _query in sample_sql()}
        for name, query in unit_source_samples():
            self.assertIn(name, names)
            self.assertFalse(sql_block_reason(query), name)
        for bad in (lambda: line_sql("purchase_in", "1;DROP"), lambda: requisition_num_sql("1 OR 1=1"),
                    lambda: pick_unit_sql("A' OR 1=1")):
            with self.assertRaises(ValueError):
                bad()

    def test_want_checks_unit_rate_and_num(self) -> None:
        with _run("7|A|2.500000|0.800000|2.000000"):
            self.assertEqual(us._want(mock.Mock(), "purchase_in", 1, "生单", ("A", 2.5, 0.8, 2)), [7])
            for want in (("B", 2.5, 0.8, 2), ("A", 5, 0.8, 2), ("A", 2.5, 0.4, 2)):
                with self.assertRaises(_Fail):
                    us._want(mock.Mock(), "purchase_in", 1, "生单", want)


if __name__ == "__main__":
    unittest.main()
