"""项目并发与红字负单价用例（stock_project_more）：登记、SQL 守卫、并发结果核对。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_project_more as pm
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_plus import _Fail
from co.e2e.casespec.stock_project_sql import cost_sql, negate_cost_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


class MoreTests(unittest.TestCase):
    def test_registered(self) -> None:
        for name in ("stock-project-concurrent", "stock-red-cost-memo"):
            self.assertIn(name, known_names())
            self.assertIn(name.replace("-", "_"), ops_run._ops())

    def test_sql_passes_guard(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        for query in (cost_sql("other_in", 1), negate_cost_sql("other_out", 1)):
            self.assertFalse(sql_block_reason(query))
        for bad in (lambda: cost_sql("other_in", "1;DROP"), lambda: negate_cost_sql("sale_out", 1)):
            with self.assertRaises((ValueError, KeyError)):
                bad()

    def test_one_failed_request_fails_and_keeps_cleanup(self) -> None:
        run = mock.Mock()
        jobs = [(pm._CREATE, {"type": "other_in"}), (pm._CREATE, {"type": "other_in"})]
        got = [(200, {"id": 5}), (409, {"code": "u8_rejected", "message": "deadlock"})]
        with mock.patch.object(pm, "fire", return_value=got), self.assertRaises(_Fail):
            pm._both(run, jobs, "同时新增")
        run.drop.assert_called_once_with("other_in", 5)


if __name__ == "__main__":
    unittest.main()
