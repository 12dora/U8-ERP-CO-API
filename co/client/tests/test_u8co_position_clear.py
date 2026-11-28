"""取消货位 position_clear：正文、预演、幂等键、本地校验和命令行。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _assert_signed, _argv, _run_main, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_idem import WRITE_ROUTES
from co.client.u8co_position_clear import POSITION_CLEAR_KINDS


def _call(doc_id: int | None = 7) -> U8Call:
    return U8Call("801", "2026", "op001", PASSWORD, "2026-09-29", doc_id)


class PositionClearTests(unittest.TestCase):
    def _send(self, action) -> tuple[str, dict]:
        with _Running() as bridge:
            action(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        return captured["path"], json.loads(captured["body"].decode("utf-8"))

    def test_whole_document_body(self) -> None:
        path, sent = self._send(lambda client: client.position_clear(_call(), "other_out"))
        self.assertEqual(path, "/u8co/v1/vouchers/position_clear")
        self.assertEqual(list(sent), _AUTH + ["type", "id"])
        self.assertEqual((sent["type"], sent["id"]), ("other_out", 7))

    def test_line_dry_run_and_key(self) -> None:
        _path, sent = self._send(lambda client: client.position_clear(_call(), "sale_out", 11))
        self.assertEqual(sent["line_id"], 11)
        _path, sent = self._send(lambda client: client.dry().position_clear(_call(), "other_in"))
        self.assertIs(sent["dry_run"], True)
        _path, sent = self._send(
            lambda client: client.position_clear(_call(), "other_in", idempotency_key="clear-1"))
        self.assertEqual(sent["idempotency_key"], "clear-1")
        self.assertIn("/v1/vouchers/position_clear", WRITE_ROUTES)

    def test_local_checks_stop_before_sending(self) -> None:
        client = U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=5)
        bad = (
            (_call(), "transfer", None),
            (_call(), "position_adjust", None),
            (_call(None), "other_out", None),
            (_call(0), "other_out", None),
            (_call(), "other_out", 0),
            (_call(), "other_out", True),
        )
        for call, kind, line in bad:
            with self.assertRaises(ValueError):
                client.position_clear(call, kind, line)
        self.assertEqual(len(POSITION_CLEAR_KINDS), 6)

    def test_command_line(self) -> None:
        seen: list[tuple] = []

        def _op(_client, call, kind, line_id=None, **extra):
            seen.append((call.doc_id, kind, line_id, extra))
            return {"ok": True}

        argv = _argv("position-clear", "--type", "other_out", "--id", "7", "--line-id", "11")
        self.assertEqual(_run_main(argv, "position_clear", _op), 0)
        self.assertEqual(seen, [(7, "other_out", 11, {})])

    def test_command_takes_dry_run_and_key(self) -> None:
        argv = _argv("position-clear", "--type", "sale_out", "--id", "7", "--dry-run", "--idempotency-key", "k1")
        parsed = _parser().parse_args(argv)
        self.assertEqual((parsed.type, parsed.id, parsed.line_id), ("sale_out", 7, None))
        self.assertTrue(parsed.dry_run)
        self.assertEqual(parsed.idempotency_key, "k1")


if __name__ == "__main__":
    unittest.main()
