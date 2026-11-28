"""总账现金流量录入（/v1/gl/vouchers/cash_flow）的请求正文、预演、幂等键和命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import os
import tempfile
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import _AUTH, SECRET, _argv, _assert_signed, make_call, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_cli_gl_cash_flow import _lines
from co.client.u8co_client import U8CoClient
from co.client.u8co_gl_arc import GlKey
from co.client.u8co_gl_cash_flow import GlCashFlowAsk
from co.client.u8co_idem import WRITE_ROUTES

_KEY = GlKey(9, "付", 12)
_FIELDS = ["period", "sign", "no", "lines"]
_SPLIT = [{"entry": 1, "cash_flow": [{"item": "07", "credit": 600}, {"item": "08", "credit": 400}]}]


class GlCashFlowClientTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[dict[str, Any], dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        return sent, captured

    def test_wire_body(self) -> None:
        ask = GlCashFlowAsk(_KEY, _SPLIT)
        sent, captured = self._send(lambda client: client.gl_cash_flow(make_call(), ask, idempotency_key="cf-12"))
        self.assertEqual(captured["path"], "/u8co/v1/gl/vouchers/cash_flow")
        self.assertEqual(list(sent), _AUTH + _FIELDS + ["idempotency_key"])
        self.assertEqual((sent["period"], sent["sign"], sent["no"]), (9, "付", 12))
        self.assertEqual(sent["lines"], _SPLIT)

    def test_clear_sends_empty_lines(self) -> None:
        sent, _captured = self._send(lambda client: client.gl_cash_flow(make_call(), GlCashFlowAsk(_KEY)))
        self.assertEqual(list(sent), _AUTH + _FIELDS)
        self.assertEqual(sent["lines"], [])

    def test_dry_client_adds_dry_run(self) -> None:
        sent, _captured = self._send(lambda client: client.dry().gl_cash_flow(make_call(), GlCashFlowAsk(_KEY, _SPLIT)))
        self.assertIs(sent["dry_run"], True)

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        flow = [{"item": "07", "debit": 1}]
        bad = (
            (GlCashFlowAsk(GlKey(13, "付", 12)), "period"),
            (GlCashFlowAsk(_KEY, [{"entry": 0, "cash_flow": flow}]), "entry"),
            (GlCashFlowAsk(_KEY, [{"entry": 1, "cash_flow": []}]), "cash_flow"),
            (GlCashFlowAsk(_KEY, [{"entry": 1}]), "entry、cash_flow"),
            (GlCashFlowAsk(_KEY, [{"entry": 1, "cash_flow": flow}, {"entry": 1, "cash_flow": flow}]), "重复"),
            (GlCashFlowAsk(_KEY, [{"entry": n, "cash_flow": flow} for n in range(1, 52)]), "50"),
        )
        for ask, word in bad:
            with self.subTest(ask=ask), self.assertRaises(ValueError) as caught:
                client.gl_cash_flow(make_call(), ask)
            self.assertIn(word, str(caught.exception))

    def test_route_and_command_are_writes(self) -> None:
        self.assertIn("/v1/gl/vouchers/cash_flow", WRITE_ROUTES)
        self.assertIn("gl-cash-flow", WRITE_COMMANDS)
        self.assertIn("gl-cash-flow", KEY_COMMANDS)

    def test_parse_file_and_clear(self) -> None:
        base = ("--period", "9", "--sign", "付", "--no", "12")
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "cf.json")
            with open(path, "w", encoding="utf-8") as handle:
                json.dump({"lines": _SPLIT}, handle, ensure_ascii=False)
            parsed = _parser().parse_args(_argv("gl-cash-flow", *base, "--file", path, "--dry-run"))
            self.assertEqual((parsed.period, parsed.sign, parsed.no, parsed.dry_run), (9, "付", 12, True))
            self.assertEqual(_lines(parsed), _SPLIT)
        parsed = _parser().parse_args(_argv("gl-cash-flow", *base, "--clear"))
        self.assertEqual(_lines(parsed), [])
        with self.assertRaises(SystemExit):
            _parser().parse_args(_argv("gl-cash-flow", *base))


if __name__ == "__main__":
    unittest.main()
