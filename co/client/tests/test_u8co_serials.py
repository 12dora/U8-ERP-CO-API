"""客户端新增库存单据时行上的 serials（序列号字符串数组）原样带上；其余类型和非字符串数组照旧拒绝。"""

from __future__ import annotations

import unittest

from co.client.u8co_rows import _create_rows, _present_lines, _rows


class SerialRowsTests(unittest.TestCase):
    def test_generate_rows_keep_serials(self) -> None:
        row = {"source_line_id": 1, "quantity": 1, "serials": ["SN1"]}
        for kind in ("product_in", "transfer"):
            self.assertEqual(_rows([row], kind=kind)[0]["serials"], ["SN1"])
        with self.assertRaises(ValueError):
            _rows([row], kind="dispatch")

    def test_update_rows_can_clear(self) -> None:
        rows = [{"op": "update", "line_id": 1, "serials": []}, {"op": "update", "line_id": 2, "serials": ["SN1"]}]
        self.assertEqual(_present_lines(rows, "product_in"), rows)
        with self.assertRaises(ValueError):
            _present_lines(rows, "dispatch")

    def test_stock_create_keeps_serials(self) -> None:
        rows = _create_rows("other_in", [{"cInvCode": "I0001", "iQuantity": 2, "serials": ["SN1", "SN2"]}, {"cInvCode": "I0002"}])
        self.assertEqual(rows[0]["serials"], ["SN1", "SN2"])
        self.assertNotIn("serials", rows[1])

    def test_other_kinds_refuse_lists(self) -> None:
        with self.assertRaises(ValueError):
            _create_rows("sale_order", [{"cInvCode": "I0001", "serials": ["SN1"]}])

    def test_serials_must_be_strings(self) -> None:
        for bad in ([], [1], "SN1"):
            with self.assertRaises(ValueError):
                _create_rows("transfer", [{"cInvCode": "I0001", "serials": bad}])

    def test_case_duplicate_key_refused(self) -> None:
        with self.assertRaises(ValueError):
            _create_rows("other_in", [{"cInvCode": "I0001", "iQuantity": 1, "Serials": ["SN1"], "serials": "x"}])


if __name__ == "__main__":
    unittest.main()
