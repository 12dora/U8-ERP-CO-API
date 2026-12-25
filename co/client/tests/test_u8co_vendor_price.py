"""供应商存货调价单的客户端：类型名单，新增、修改、审核正文里的 overwrite。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _argv, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_client import U8Call, U8CoClient, VoucherDraft, VoucherEdit
from co.client.u8co_kinds import CREATABLE_KINDS, DELETABLE_KINDS, KIND_NAMES, UPDATABLE_KINDS, VERIFIABLE_KINDS

_KIND = "vendor_price_adjust"
_LINE = {"cvencode": "S900001", "cinvcode": "I900001", "itaxunitprice": 11.3}


def _sent(run: object, action: str = "") -> dict:
    with _Running() as bridge:
        call = U8Call("801", "2026", "op001", PASSWORD, "2026-01-05", 6, action)
        run(U8CoClient(bridge.base_url, SECRET, timeout=5), call)
        captured = bridge.capture
    return json.loads(captured["body"].decode("utf-8"))


class VendorPriceTests(unittest.TestCase):
    def test_kind_lists(self) -> None:
        for names in (KIND_NAMES, CREATABLE_KINDS, DELETABLE_KINDS, UPDATABLE_KINDS, VERIFIABLE_KINDS):
            self.assertIn(_KIND, names)

    def test_overwrite_is_sent_only_when_given(self) -> None:
        sent = _sent(lambda client, call: client.verify_voucher(call, _KIND), "verify")
        self.assertEqual(list(sent), _AUTH + ["type", "id", "action"])
        sent = _sent(lambda client, call: client.verify_voucher(call, _KIND, True), "verify")
        self.assertIs(sent["overwrite"], True)
        sent = _sent(lambda client, call: client.create_voucher(call, VoucherDraft(_KIND, {}, [_LINE], True)))
        self.assertIs(sent["overwrite"], True)
        edit = VoucherEdit(_KIND, {"cmainmemo": "x"}, None, overwrite=True)
        self.assertIs(_sent(lambda client, call: client.update_voucher(call, edit))["overwrite"], True)

    def test_other_kinds_refuse_overwrite(self) -> None:
        call = U8Call("801", "2026", "op001", PASSWORD, "2026-01-05", 6, "verify")
        with self.assertRaises(ValueError):
            U8CoClient("http://127.0.0.1:1", SECRET, timeout=1).verify_voucher(call, "purchase_order", True)

    def test_cli_flag(self) -> None:
        args = _parser().parse_args(_argv("verify", "--type", _KIND, "--id", "6", "--action", "verify", "--overwrite"))
        self.assertIs(args.overwrite, True)


if __name__ == "__main__":
    unittest.main()
