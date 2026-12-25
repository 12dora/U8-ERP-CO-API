"""货位流水 stock/position_moves 和现存量增量：请求字段与命令行。"""

from __future__ import annotations

import unittest
from typing import Any

from co.client.u8co_client import U8CoClient
from co.client.u8co_gl_arc import StockQuery
from co.client.u8co_stock import StockMovesQuery
from co.client.tests.test_u8co_gl_arc import _argv, _call, _run_main


def _sent(run) -> tuple[str, dict[str, Any]]:
    client = U8CoClient("http://192.0.2.10:8765/u8co", "00" * 32)
    seen: list[tuple[str, dict[str, Any]]] = []
    client.call = lambda route, fields: seen.append((route, fields)) or {}  # type: ignore[method-assign]
    run(client)
    return seen[0]


class StockMovesTests(unittest.TestCase):
    def test_fields(self) -> None:
        query = StockMovesQuery(
            wh="01", position="A1", doc_type="other_out", doc_id=5, date_from="2026-09-01", changed_since="7", after=0
        )
        route, fields = _sent(lambda c: c.stock_position_moves(_call(), query))
        self.assertEqual(route, "/v1/stock/position_moves")
        got = {key: fields[key] for key in list(fields)[5:]}
        self.assertEqual(
            got,
            {
                "wh": "01", "position": "A1", "doc_type": "other_out", "doc_id": 5, "date_from": "2026-09-01",
                "changed_since": "7", "after": 0,
            },
        )

    def test_current_stock_changed_since(self) -> None:
        _route, fields = _sent(lambda c: c.stock_current(_call(), StockQuery(changed_since="7")))
        self.assertEqual(fields["changed_since"], "7")

    def test_bad_values_are_refused(self) -> None:
        for query in (
            StockMovesQuery(doc_id=5),
            StockMovesQuery(doc_type="nope"),
            StockMovesQuery(position="A\n"),
            StockMovesQuery(changed_since="x"),
            StockMovesQuery(date_from="2026-09-02", date_to="2026-09-01"),
        ):
            with self.assertRaises(ValueError):
                _sent(lambda c, q=query: c.stock_position_moves(_call(), q))

    def test_code_text(self) -> None:
        query = StockMovesQuery(position="一区_%", wh="W" * 60)
        _route, fields = _sent(lambda c: c.stock_position_moves(_call(), query))
        self.assertEqual((fields["position"], fields["wh"]), ("一区_%", "W" * 60))
        _route, fields = _sent(lambda c: c.stock_current(_call(), StockQuery(wh="W" * 60)))
        self.assertEqual(fields["wh"], "W" * 60)

    def test_command_line(self) -> None:
        seen: list[StockMovesQuery] = []

        def _moves(self: U8CoClient, call: Any, query: StockMovesQuery) -> dict[str, Any]:
            seen.append(query)
            return {"ok": True}

        argv = _argv("stock-moves", "--position", "A1", "--doc-type", "other_out", "--doc-id", "5", "--after", "15")
        self.assertEqual(_run_main(argv, "stock_position_moves", _moves), 0)
        self.assertEqual(seen, [StockMovesQuery(position="A1", doc_type="other_out", doc_id=5, after=15)])


if __name__ == "__main__":
    unittest.main()
