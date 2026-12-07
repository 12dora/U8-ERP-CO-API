"""销售报价单（sale_quote）的类型名单，以及销售订单参照报价单（sale_order ← sale_quote）的客户端正文与命令行解析。
只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _argv, _JsonFile, _Running
from co.client.u8co_cli import _gen_draft, _parser
from co.client.u8co_client import U8Call, U8CoClient, VoucherGen
from co.client.u8co_kinds import (
    CLOSABLE_KINDS,
    CREATABLE_KINDS,
    DELETABLE_KINDS,
    GENERATE_SOURCES,
    KIND_NAMES,
    SOURCE_TYPES,
    UPDATABLE_KINDS,
    VERIFIABLE_KINDS,
    whole_generate,
)
from co.client.u8co_reports_trace import TRACE_KINDS


def _sent(draft: VoucherGen) -> dict:
    with _Running() as bridge:
        call = U8Call("801", "2026", "op001", PASSWORD, "2026-09-28", 6)
        U8CoClient(bridge.base_url, SECRET, timeout=5).generate_voucher(call, draft)
        captured = bridge.capture
    return json.loads(captured["body"].decode("utf-8"))


class SaleQuoteTests(unittest.TestCase):
    def test_kind_lists(self) -> None:
        for names in (KIND_NAMES, CREATABLE_KINDS, DELETABLE_KINDS, UPDATABLE_KINDS, VERIFIABLE_KINDS, TRACE_KINDS):
            self.assertIn("sale_quote", names)
        self.assertNotIn("sale_quote", CLOSABLE_KINDS)
        self.assertEqual(KIND_NAMES[-1], "ar_refund")  # 应收应付仍在最后
        self.assertEqual(GENERATE_SOURCES["sale_order"], ("sale_quote",))
        self.assertIn("sale_quote", SOURCE_TYPES)
        self.assertTrue(whole_generate("sale_order", "sale_quote"))
        self.assertTrue(whole_generate("sale_order"))  # 缺省来源即报价单
        self.assertFalse(whole_generate("sale_invoice"))  # 缺省来源发货单仍要 lines

    def test_generate_whole_quote_omits_lines(self) -> None:
        sent = _sent(VoucherGen("sale_order", None, None, "sale_quote"))
        self.assertEqual(list(sent), _AUTH + ["type", "id", "source_type"])
        lines = [{"source_line_id": 41, "quantity": 2}]
        sent = _sent(VoucherGen("sale_order", {"dDate": "2026-09-28"}, lines, "sale_quote"))
        self.assertEqual((sent["type"], sent["source_type"], sent["lines"]), ("sale_order", "sale_quote", lines))

    def test_cli_lines_optional(self) -> None:
        with _JsonFile({"head": {"cMemo": "x"}}) as path:
            args = _parser().parse_args(
                _argv("generate", "--type", "sale_order", "--id", "6", "--file", path, "--source-type", "sale_quote"),
            )
            draft = _gen_draft(args)
            self.assertEqual((draft.source_type, draft.lines), ("sale_quote", None))

    def test_generate_whole_quote_default_source(self) -> None:
        sent = _sent(VoucherGen("sale_order", None, None))
        self.assertEqual(list(sent), _AUTH + ["type", "id"])

    def test_cli_lines_optional_default_source(self) -> None:
        with _JsonFile({"head": {"cMemo": "x"}}) as path:
            args = _parser().parse_args(_argv("generate", "--type", "sale_order", "--id", "6", "--file", path))
            draft = _gen_draft(args)
            self.assertEqual((draft.source_type, draft.lines), ("", None))


if __name__ == "__main__":
    unittest.main()
