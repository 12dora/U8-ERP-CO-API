"""汇兑损益结转（/v1/gl/transfer/fx）的请求正文、预演、幂等键和命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import _AUTH, SECRET, _argv, _assert_signed, make_call, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_client import U8CoClient
from co.client.u8co_gl_transfer import GlFxAsk
from co.client.u8co_idem import WRITE_ROUTES


class GlFxClientTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[dict[str, Any], dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        return sent, captured

    def test_wire_body_minimal(self) -> None:
        sent, captured = self._send(lambda client: client.gl_transfer_fx(make_call(), GlFxAsk(2026, 9)))
        self.assertEqual(captured["path"], "/u8co/v1/gl/transfer/fx")
        self.assertEqual(list(sent), _AUTH + ["fiscal_year", "period"])

    def test_wire_body_full(self) -> None:
        ask = GlFxAsk(2026, 9, ("801", "802"), True, "转", 12, True)
        sent, _captured = self._send(lambda client: client.gl_transfer_fx(make_call(), ask, idempotency_key="fx-1"))
        self.assertEqual(
            list(sent),
            _AUTH + ["fiscal_year", "period", "accounts", "by_person", "sign", "no", "confirm_unposted", "idempotency_key"],
        )
        self.assertEqual(sent["accounts"], ["801", "802"])

    def test_dry_run(self) -> None:
        sent, _captured = self._send(lambda client: client.dry().gl_transfer_fx(make_call(), GlFxAsk(2026, 9)))
        self.assertIs(sent["dry_run"], True)

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        bad = (
            (GlFxAsk(2026, 13), "period"),
            (GlFxAsk(99, 9), "fiscal_year"),
            (GlFxAsk(2026, 9, ("",)), "accounts"),
            (GlFxAsk(2026, 9, sign="转账凭证"), "sign"),
            (GlFxAsk(2026, 9, no=0), "no"),
        )
        for ask, word in bad:
            with self.subTest(ask=ask), self.assertRaises(ValueError) as caught:
                client.gl_transfer_fx(make_call(), ask)
            self.assertIn(word, str(caught.exception))

    def test_route_and_command_are_registered(self) -> None:
        self.assertIn("/v1/gl/transfer/fx", WRITE_ROUTES)
        self.assertIn("gl-transfer-fx", WRITE_COMMANDS)
        self.assertIn("gl-transfer-fx", KEY_COMMANDS)

    def test_cli_parses_fx(self) -> None:
        parsed = _parser().parse_args(
            _argv("gl-transfer-fx", "--fiscal-year", "2026", "--period", "9", "--account", "801", "--account", "802",
                  "--sign", "转", "--confirm-unposted", "--dry-run")
        )
        self.assertEqual((parsed.fiscal_year, parsed.period, parsed.account, parsed.sign), (2026, 9, ["801", "802"], "转"))
        self.assertTrue(parsed.confirm_unposted and parsed.dry_run)
        self.assertFalse(parsed.by_person)
        self.assertIsNone(parsed.no)


if __name__ == "__main__":
    unittest.main()
