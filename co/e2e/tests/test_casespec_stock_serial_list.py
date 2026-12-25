"""序列号查询用例（stock_serial_list）：登记和账套未准备时的回放。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import stock_serial_list
from co.e2e.casespec.catalog import build_cases
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.ops_run import has_op


class StockSerialListTests(unittest.TestCase):
    def test_registered(self) -> None:
        names = [case.name for case in build_cases({})]
        self.assertEqual(names.count("stock-serial-list"), 1)
        self.assertTrue(has_op("stock_serial_list"))
        for path in ("co/bridge/src/ListSnState.cs", "co/bridge/src/ListSnHistory.cs"):
            self.assertIn("stock-serial-list", select_changed([path], names))

    def test_malformed_rows_fail_the_case(self) -> None:
        with self.assertRaises(stock_serial_list._Fail):
            stock_serial_list._texts([{"sn": "A"}, {}], ("sn",), "翻页")
        self.assertEqual(stock_serial_list._texts([{"sn": "A"}], ("sn",), "翻页"), [("A",)])

    def test_not_prepared_reads_both_routes(self) -> None:
        run = mock.Mock()
        run.pick.return_value = None
        with self.assertRaises(stock_serial_list._NotApplicable):
            stock_serial_list._body(run)
        self.assertEqual([call.args[0] for call in run.ok.call_args_list],
                         ["/v1/stock/serials", "/v1/stock/serial_history"])
        run.made.assert_not_called()


if __name__ == "__main__":
    unittest.main()
