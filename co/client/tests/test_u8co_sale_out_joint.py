"""销售出库单修改的复合参数 dispatch、reverify（u8co_sale_out_joint）：库方法和命令行原样转发，别的类型拒绝。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _argv, _JsonFile, _Running
from co.client.u8co_cli import _edit_draft, _parser
from co.client.u8co_client import U8Call, U8CoClient, VoucherEdit
from co.client.u8co_sale_out_joint import joint_fields

_HEAD = {"ddate": "2026-01-15"}
_LINES = [{"op": "update", "line_id": 7, "iquantity": 12}]
_DISP = {"id": 5, "lines": [{"line_id": 50, "iquantity": 12}]}


class SaleOutJointTests(unittest.TestCase):
    def test_update_body_carries_joint(self) -> None:
        with _Running() as bridge:
            call = U8Call("801", "2026", "op001", PASSWORD, "2026-09-28", 9)
            edit = VoucherEdit("sale_out", _HEAD, _LINES, {"dispatch": _DISP, "reverify": True})
            U8CoClient(bridge.base_url, SECRET, timeout=5).update_voucher(call, edit)
            captured = bridge.capture
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertEqual(list(sent), _AUTH + ["type", "id", "head", "lines", "dispatch", "reverify"])
        self.assertEqual((sent["dispatch"], sent["reverify"]), (_DISP, True))

    def test_refusals(self) -> None:
        self.assertEqual(joint_fields("dispatch", None), {})
        for kind, extra in (
            ("dispatch", {"reverify": True}),
            ("sale_out", {"reverify": "yes"}),
            ("sale_out", {"dispatch": [1]}),
            ("sale_out", {"other": 1}),
            ("sale_out", {"unverify": 1}),
            ("sale_out", {"reverify": True, "unverify": True}),
        ):
            with self.assertRaises(ValueError):
                joint_fields(kind, extra)

    def test_unverify_passes(self) -> None:
        disp = {"id": 5, "ddate": "2026-01-14"}
        self.assertEqual(joint_fields("sale_out", {"dispatch": disp, "unverify": True}), {"dispatch": disp, "unverify": True})

    def test_cli_reads_joint_from_file(self) -> None:
        with _JsonFile({"head": _HEAD, "lines": _LINES, "dispatch": _DISP, "reverify": False}) as path:
            edit = _edit_draft(_parser().parse_args(_argv("update", "--type", "sale_out", "--id", "9", "--file", path)))
        self.assertEqual(edit.extra, {"dispatch": _DISP, "reverify": False})
        with _JsonFile({"head": _HEAD, "other": 1}) as path:
            with self.assertRaises(SystemExit):
                _edit_draft(_parser().parse_args(_argv("update", "--type", "sale_out", "--id", "9", "--file", path)))


if __name__ == "__main__":
    unittest.main()
