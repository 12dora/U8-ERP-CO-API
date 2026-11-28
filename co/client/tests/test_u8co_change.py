"""已审核单据变更 voucher_change：正文、幂等键、本地校验和命令行。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import os
import tempfile
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _assert_signed, _argv, _run_main, _Running
from co.client.u8co_change import VoucherChange
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_idem import WRITE_ROUTES

_ID = 1000000001
_HEAD = {"cMemo": "变更"}
_LINES = [{"op": "update", "line_id": 7, "iQuantity": 120}]


def _call(doc_id: int | None = _ID) -> U8Call:
    return U8Call("801", "2026", "op001", PASSWORD, "2026-09-27", doc_id)


def _change(**over: Any) -> VoucherChange:
    values: dict[str, Any] = {"kind": "dispatch", "head": dict(_HEAD), "lines": list(_LINES), "reason": None}
    values.update(over)
    return VoucherChange(**values)


class ChangeTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_full_body(self) -> None:
        path, sent = self._send(lambda client: client.voucher_change(_call(), _change(reason=" 客户追加 ")))
        self.assertEqual(path, "/u8co/v1/vouchers/change")
        self.assertEqual((sent["type"], sent["id"]), ("dispatch", _ID))
        self.assertEqual(sent["head"], _HEAD)
        self.assertEqual(sent["lines"], _LINES)
        self.assertEqual(sent["reason"], "客户追加")

    def test_reason_and_empty_parts_are_omitted(self) -> None:
        _path, sent = self._send(lambda client: client.voucher_change(_call(), _change(kind="purchase_order", head=None)))
        self.assertNotIn("reason", sent)
        self.assertNotIn("head", sent)

    def test_key_is_sent(self) -> None:
        _path, sent = self._send(lambda client: client.voucher_change(_call(), _change(), idempotency_key="chg-1"))
        self.assertEqual(sent["idempotency_key"], "chg-1")

    def test_local_checks(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        bad = (
            (_call(None), _change(), "id"),
            (_call(), _change(kind="sale_invoice"), "type"),
            (_call(), _change(head=None, lines=None), "没有要变更的内容"),
            (_call(), _change(kind="sale_order", reason="x"), "发货单"),
            (_call(), _change(reason="   "), "长度"),
            (_call(), _change(reason="a" * 121), "长度"),
            (_call(), _change(reason="a\tb"), "控制字符"),
        )
        for call, change, word in bad:
            with self.subTest(word=word), self.assertRaises(ValueError) as caught:
                client.voucher_change(call, change)
            self.assertIn(word, str(caught.exception))

    def test_route_is_a_write(self) -> None:
        self.assertIn("/v1/vouchers/change", WRITE_ROUTES)


class CliTests(unittest.TestCase):
    def test_command_takes_dry_run_and_key(self) -> None:
        self.assertIn("voucher-change", WRITE_COMMANDS)
        self.assertIn("voucher-change", KEY_COMMANDS)
        parsed = _parser().parse_args(
            _argv("voucher-change", "--type", "sale_order", "--id", "7", "--file", "x.json", "--dry-run",
                  "--idempotency-key", "k1")
        )
        self.assertEqual((parsed.type, parsed.id, parsed.file, parsed.reason), ("sale_order", 7, "x.json", None))
        self.assertTrue(parsed.dry_run)
        self.assertEqual(parsed.idempotency_key, "k1")

    def test_type_is_limited(self) -> None:
        with self.assertRaises(SystemExit):
            _parser().parse_args(_argv("voucher-change", "--type", "sale_invoice", "--id", "7", "--file", "x.json"))

    def test_main_builds_the_change(self) -> None:
        seen: dict[str, Any] = {}

        def _op(self: U8CoClient, call: U8Call, change: VoucherChange, **kw: object) -> dict[str, object]:
            del kw
            seen.update(call=call, change=change, dry=self._dry)
            return {"ok": True}

        with tempfile.NamedTemporaryFile("w", suffix=".json", delete=False, encoding="utf-8") as handle:
            json.dump({"head": _HEAD, "lines": _LINES}, handle)
        try:
            argv = _argv("voucher-change", "--type", "dispatch", "--id", str(_ID), "--file", handle.name,
                         "--reason", "客户追加", "--dry-run")
            code = _run_main(argv, "voucher_change", _op)
        finally:
            os.unlink(handle.name)
        self.assertEqual(code, 0)
        self.assertEqual(seen["change"], _change(reason="客户追加"))
        self.assertEqual(seen["call"].doc_id, _ID)
        self.assertTrue(seen["dry"])


if __name__ == "__main__":
    unittest.main()
