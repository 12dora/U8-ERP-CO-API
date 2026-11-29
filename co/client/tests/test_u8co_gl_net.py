"""凭证整理（/v1/gl/vouchers/compact）、总账选项修改（/v1/gl/options）的请求正文、预演、幂等键、本地校验和命令行解析。
只监听 127.0.0.1。"""

from __future__ import annotations

import json
import os
import tempfile
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import _AUTH, SECRET, _argv, _assert_signed, make_call, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_cli_gl_net import _items
from co.client.u8co_client import U8CoClient
from co.client.u8co_gl_net import GL_COMPACT_ROUTE, GL_OPTIONS_ROUTE, GlCompactAsk
from co.client.u8co_idem import WRITE_ROUTES


class GlNetClientTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[dict[str, Any], dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        return sent, captured

    def test_compact_wire_body(self) -> None:
        ask = GlCompactAsk(9, 2026, "date")
        sent, captured = self._send(lambda client: client.gl_compact(make_call(), ask, idempotency_key="cp-9"))
        self.assertEqual(captured["path"], "/u8co" + GL_COMPACT_ROUTE)
        self.assertEqual(list(sent), _AUTH + ["fiscal_year", "period", "order", "idempotency_key"])
        self.assertEqual((sent["fiscal_year"], sent["period"], sent["order"]), (2026, 9, "date"))

    def test_compact_default_order_and_dry(self) -> None:
        sent, _captured = self._send(lambda client: client.dry().gl_compact(make_call(), GlCompactAsk(9)))
        self.assertEqual(list(sent)[: len(_AUTH) + 2], _AUTH + ["period", "order"])
        self.assertEqual(sent["order"], "number")
        self.assertIs(sent["dry_run"], True)

    def test_options_wire_body(self) -> None:
        items = {"bAllowUnCheckOther": False, "iXchgRateStl": 4}
        sent, captured = self._send(lambda client: client.gl_options(make_call(), items))
        self.assertEqual(captured["path"], "/u8co" + GL_OPTIONS_ROUTE)
        self.assertEqual(list(sent), _AUTH + ["items"])
        self.assertEqual(sent["items"], items)

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        for ask, word in ((GlCompactAsk(13), "period"), (GlCompactAsk(9, 1899), "fiscal_year"), (GlCompactAsk(9, None, "x"), "order")):
            with self.subTest(ask=ask), self.assertRaises(ValueError) as caught:
                client.gl_compact(make_call(), ask)
            self.assertIn(word, str(caught.exception))
        bad = (
            ({}, "1 到 30"),
            ({f"b{i}": True for i in range(31)}, "1 到 30"),
            ({"b'x": True}, "英文名"),
            ({"bCashCode": True, "BCASHCODE": False}, "重复"),
            ({"bCashCode": 1.5}, "布尔、整数或字符串"),
        )
        for items, word in bad:
            with self.subTest(items=items), self.assertRaises(ValueError) as caught:
                client.gl_options(make_call(), items)
            self.assertIn(word, str(caught.exception))

    def test_routes_and_commands_are_writes(self) -> None:
        for route in (GL_COMPACT_ROUTE, GL_OPTIONS_ROUTE):
            self.assertIn(route, WRITE_ROUTES)
        for name in ("gl-compact", "gl-options"):
            self.assertIn(name, WRITE_COMMANDS)
            self.assertIn(name, KEY_COMMANDS)

    def test_parse_compact(self) -> None:
        parsed = _parser().parse_args(_argv("gl-compact", "--period", "9", "--order", "audit", "--dry-run"))
        self.assertEqual((parsed.period, parsed.fiscal_year, parsed.order, parsed.dry_run), (9, None, "audit", True))
        with self.assertRaises(SystemExit):
            _parser().parse_args(_argv("gl-compact", "--period", "9", "--order", "voucher"))

    def test_parse_options_set_and_file(self) -> None:
        parsed = _parser().parse_args(
            _argv("gl-options", "--set", "bCashCode=true", "--set", "iXchgRateStl=4", "--set", "cSepChar=-")
        )
        self.assertEqual(_items(parsed), {"bCashCode": "true", "iXchgRateStl": "4", "cSepChar": "-"})
        parsed = _parser().parse_args(_argv("gl-options", "--set", "cAccArchivePort=8080"))
        self.assertEqual(_items(parsed), {"cAccArchivePort": "8080"})
        with self.assertRaises(SystemExit):
            _items(_parser().parse_args(_argv("gl-options", "--set", "bCashCode=true", "--set", "BCASHCODE=false")))
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "options.json")
            with open(path, "w", encoding="utf-8") as handle:
                json.dump({"items": {"bAllowSameCheck": False}}, handle)
            parsed = _parser().parse_args(_argv("gl-options", "--file", path))
            self.assertEqual(_items(parsed), {"bAllowSameCheck": False})
        with self.assertRaises(SystemExit):
            _items(_parser().parse_args(_argv("gl-options", "--set", "bCashCode")))
        with self.assertRaises(SystemExit):
            _parser().parse_args(_argv("gl-options"))


if __name__ == "__main__":
    unittest.main()
