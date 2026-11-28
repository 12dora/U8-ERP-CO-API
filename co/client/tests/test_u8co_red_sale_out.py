"""红字销售出库参照退货单（sale_out ← sale_return）的客户端正文与命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _argv, _JsonFile, _Running
from co.client.u8co_cli import _gen_draft, _parser
from co.client.u8co_client import U8Call, U8CoClient, VoucherGen
from co.client.u8co_kinds import GENERATE_SOURCES, SOURCE_TYPES, check_source, whole_generate

_LINES = [{"source_line_id": 41, "quantity": 2, "cbatch": "DEMO-001"}]


def _sent(draft: VoucherGen) -> dict:
    with _Running() as bridge:
        call = U8Call("801", "2026", "op001", PASSWORD, "2026-11-28", 6)
        U8CoClient(bridge.base_url, SECRET, timeout=5).generate_voucher(call, draft)
        captured = bridge.capture
    return json.loads(captured["body"].decode("utf-8"))


class RedSaleOutTests(unittest.TestCase):
    def test_sources(self) -> None:
        self.assertEqual(GENERATE_SOURCES["sale_out"], ("dispatch", "sale_return"))
        self.assertEqual(check_source("sale_out", "sale_return"), "sale_return")
        self.assertIn("sale_return", SOURCE_TYPES)
        self.assertTrue(whole_generate("sale_out", "sale_return"))
        with self.assertRaises(ValueError):
            check_source("sale_out", "sale_invoice")

    def test_generate_with_lines(self) -> None:
        sent = _sent(VoucherGen("sale_out", None, _LINES, "sale_return"))
        self.assertEqual(list(sent), _AUTH + ["type", "id", "source_type", "lines"])
        self.assertEqual((sent["type"], sent["id"], sent["source_type"]), ("sale_out", 6, "sale_return"))
        self.assertEqual(sent["lines"], _LINES)

    def test_generate_whole_return_omits_lines(self) -> None:
        sent = _sent(VoucherGen("sale_out", None, None, "sale_return"))
        self.assertEqual(list(sent), _AUTH + ["type", "id", "source_type"])

    def test_cli_whole(self) -> None:
        with _JsonFile({}) as path:
            args = _parser().parse_args(
                _argv("generate", "--type", "sale_out", "--id", "6", "--file", path, "--source-type", "sale_return"),
            )
            draft = _gen_draft(args)
            self.assertEqual((draft.kind, draft.source_type, draft.lines), ("sale_out", "sale_return", None))


if __name__ == "__main__":
    unittest.main()
