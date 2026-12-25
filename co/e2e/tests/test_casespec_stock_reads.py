"""库存增量读取用例（stock_reads）的登记和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_reads import stock_moves, stock_read_cases, stock_since
from co.e2e.tests import support
from co.e2e.tests.test_casespec_report_stock import _SPEC, _STEP, _env, _page, _Replay

_CUR = "/v1/stock/current"
_MOVES = "/v1/stock/position_moves"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class StockReadCaseTests(unittest.TestCase):
    def test_cases_registered_with_ops(self) -> None:
        names = known_names()
        for spec in stock_read_cases():
            self.assertEqual(names.count(spec.name), 1, spec.name)
            self.assertTrue(all(ops_run.has_op(step.sql_name) for step in spec.steps))

    def test_current_since(self) -> None:
        pages = [_page([{"ufts": "9"}]), _page([{"ufts": "9"}]), _page([], watermark="20"), _page([])]
        client = _Replay({_CUR: pages})
        self.assertEqual(stock_since(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[1][1]["changed_since"], "8")
        self.assertNotIn("nonzero", client.calls[1][1])
        old = _Replay({_CUR: [_page([{"ufts": "9"}]), _page([{"ufts": "8"}])]})
        self.assertEqual(stock_since(_env(old), _SPEC, _STEP)[0], "FAIL")
        self.assertEqual(stock_since(_env(_Replay({_CUR: [_page([])]})), _SPEC, _STEP)[0], "N/A")

    def test_moves_and_positions(self) -> None:
        move = {"id": 3, "doc_type": "other_out", "doc_id": 5, "line_id": 7, "position": "A1", "ufts": "9"}
        pages = [_page([move], watermark="20"), _page([move]), _page([move])]
        line = {"autoid": "7", "positions": [{"cposcode": "A1"}]}
        client = _Replay({_MOVES: pages, "/v1/vouchers/load": [{"ok": True, "lines": [line]}]})
        self.assertEqual(stock_moves(_env(client), _SPEC, _STEP)[0], "PASS")
        bare = {"ok": True, "lines": [{"autoid": "7"}]}
        client = _Replay({_MOVES: list(pages), "/v1/vouchers/load": [bare]})
        self.assertIn("positions", stock_moves(_env(client), _SPEC, _STEP)[1])
        self.assertEqual(stock_moves(_env(_Replay({_MOVES: [_page([])]})), _SPEC, _STEP)[0], "N/A")


if __name__ == "__main__":
    unittest.main()
