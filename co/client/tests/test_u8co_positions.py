"""客户端的入出库单明细行可带 positions（一行多个货位的对象数组），新增、修改、生单原样带上；其余类型照旧拒绝。"""

from __future__ import annotations

import unittest

from co.client.u8co_invoice import _sources
from co.client.u8co_rows import POSITION_KINDS, _create_rows, _gen_lines, _present_lines

_BINS = [{"cposcode": "P1", "iquantity": 2}, {"cposcode": "P2", "iquantity": 3}]


class PositionRowsTests(unittest.TestCase):
    def test_stock_rows_keep_positions(self) -> None:
        for kind in POSITION_KINDS:
            with self.subTest(kind=kind):
                rows = _create_rows(kind, [{"cInvCode": "I0001", "iQuantity": 5, "positions": _BINS}])
                self.assertEqual(rows[0]["positions"], _BINS)
                rows = _present_lines([{"op": "update", "line_id": 3, "positions": _BINS}], kind)
                self.assertEqual(rows, [{"op": "update", "line_id": 3, "positions": _BINS}])
                rows = _gen_lines(kind, [{"source_line_id": 3, "quantity": 5, "positions": _BINS}])
                self.assertEqual(rows[0]["positions"], _BINS)

    def test_sources_keep_positions(self) -> None:
        sources = [{"id": 5, "lines": [{"source_line_id": 3, "quantity": 5, "positions": _BINS}]}]
        for kind in ("purchase_in", "material_out", "product_in"):
            self.assertEqual(_sources(sources, kind), sources)
        with self.assertRaises(ValueError):
            _sources(sources, "sale_invoice")

    def test_other_kinds_refuse_positions(self) -> None:
        for kind in ("transfer", "sale_order"):
            with self.assertRaises(ValueError):
                _create_rows(kind, [{"cInvCode": "I0001", "positions": _BINS}])

    def test_items_are_flat(self) -> None:
        with self.assertRaises(ValueError):
            _create_rows("other_in", [{"cInvCode": "I0001", "positions": [{"cposcode": ["P1"]}]}])


if __name__ == "__main__":
    unittest.main()
