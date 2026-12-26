"""参照生成销售出库单的单号（head.ccode）和 code_to_head：客户端正文与命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _argv, _JsonFile, _Running
from co.client.u8co_cli import _gen_draft, _parser
from co.client.u8co_client import U8Call, U8CoClient, VoucherGen
from co.client.u8co_sale_out_joint import code_fields, over_fields

_LINES = [{"source_line_id": 41, "quantity": 2}]


def _sent(draft: VoucherGen) -> dict:
    with _Running() as bridge:
        call = U8Call("801", "2026", "op001", PASSWORD, "2026-11-28", 6)
        U8CoClient(bridge.base_url, SECRET, timeout=5).generate_voucher(call, draft)
        captured = bridge.capture
    return json.loads(captured["body"].decode("utf-8"))


class SaleOutCodeTests(unittest.TestCase):
    def test_code_and_names_are_sent(self) -> None:
        sent = _sent(VoucherGen("sale_out", {"ccode": "DEMO-001"}, _LINES, code_to_head=["chdefine5"]))
        self.assertEqual((sent["head"], sent["code_to_head"]), ({"ccode": "DEMO-001"}, ["chdefine5"]))
        self.assertNotIn("code_to_head", _sent(VoucherGen("sale_out", None, _LINES)))

    def test_only_sale_out_takes_a_list_of_names(self) -> None:
        self.assertEqual(code_fields("dispatch", None), {})
        for kind, names in (("dispatch", ["chdefine5"]), ("sale_out", []), ("sale_out", "chdefine5"), ("sale_out", [5])):
            with self.assertRaises(ValueError):
                code_fields(kind, names)

    def test_allow_over_dispatch(self) -> None:
        self.assertIs(_sent(VoucherGen("sale_out", None, _LINES, allow_over_dispatch=True))["allow_over_dispatch"], True)
        self.assertNotIn("allow_over_dispatch", _sent(VoucherGen("sale_out", None, _LINES)))
        for kind, allow in (("dispatch", True), ("sale_out", 1), ("sale_out", "true")):
            with self.assertRaises(ValueError):
                over_fields(kind, allow)
        with _JsonFile({"lines": _LINES, "allow_over_dispatch": True}) as path:
            draft = _gen_draft(_parser().parse_args(_argv("generate", "--type", "sale_out", "--id", "6", "--file", path)))
        self.assertEqual((draft.code_to_head, draft.allow_over_dispatch), (None, True))
        with _JsonFile({"lines": _LINES, "allow_over_dispatch": None}) as path, self.assertRaises(SystemExit):
            _gen_draft(_parser().parse_args(_argv("generate", "--type", "sale_out", "--id", "6", "--file", path)))

    def test_split_by_keeps_its_position(self) -> None:
        draft = VoucherGen("material_out", {}, _LINES, "limit_issue", None, ["cdepcode"])
        self.assertEqual((draft.split_by, draft.allow_over_dispatch), (["cdepcode"], None))

    def test_null_warehouse_is_dropped(self) -> None:
        line = {"source_line_id": 11, "quantity": 1}
        self.assertEqual(_sent(VoucherGen("sale_out", None, [{**line, "cWhCode": None}]))["lines"], [line])
        for kind, more in (("dispatch", {"cwhcode": None}), ("sale_out", {"cwhcode": None, "CWHCODE": "W02"})):
            with self.assertRaises(ValueError):
                _sent(VoucherGen(kind, None, [{**line, **more}]))

    def test_command_line_file(self) -> None:
        with _JsonFile({"lines": _LINES, "code_to_head": ["chdefine5"]}) as path:
            draft = _gen_draft(_parser().parse_args(_argv("generate", "--type", "sale_out", "--id", "6", "--file", path)))
            self.assertEqual(draft.code_to_head, ["chdefine5"])
            with self.assertRaises(SystemExit):
                _gen_draft(_parser().parse_args(_argv("generate", "--type", "dispatch", "--id", "6", "--file", path)))


if __name__ == "__main__":
    unittest.main()
