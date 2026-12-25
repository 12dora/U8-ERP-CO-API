"""来料检验链与参照合并检验的采购入库用例（qm_chain）：登记、SQL 形状、累计数核对。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import qm_chain as qc
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.qm_chain_sql import levels_sql, qm_chain_samples
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "purchase-in-merged-check"


def _merged(cells: list[str], cell: str) -> qc._Merged:
    run = mock.Mock()
    run.env.today = "2026-01-05"
    run.cells.return_value = cells
    run.cell.return_value = cell
    return qc._Merged(run, 200, ["100", "101"], "01")


class ChainTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertIn(_NAME, known_names())
        self.assertIn("purchase_in_merged_check", ops_run._ops())

    def test_sql_passes_guard(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        names = {name for name, _query in sample_sql()}
        for name, query in qm_chain_samples():
            self.assertIn(name, names)
            self.assertFalse(sql_block_reason(query), name)
        with self.assertRaises(ValueError):
            levels_sql("200", ["1;DROP"])

    def test_lines_follow_the_arrival_order(self) -> None:
        merged = _merged(["8|101|0.0000|0", "9|100|0.0000|0"], "")
        self.assertEqual(merged.lines, [9, 8])
        self.assertEqual(merged.body((9, 1))["lines"], [{"source_line_id": 9, "quantity": 1}])

    def test_levels(self) -> None:
        merged = _merged(["8|100|1.0000|0", "9|101|3.0000|1"], "4.0000|0|1.0000|1.0000|3.0000|3.0000")
        merged.want("入库后", 1, 3)
        with self.assertRaises(_Fail):
            merged.want("入库后", 1, 2)
        merged.run.cell.return_value = "3.0000|0|1.0000|1.0000|3.0000|3.0000"
        with self.assertRaises(_Fail):
            merged.want("入库后", 1, 3)


if __name__ == "__main__":
    unittest.main()
