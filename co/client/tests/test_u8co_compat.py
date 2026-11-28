"""U8 兼容性自检 compat/status、compat/check：正文、签名、本地校验和命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import contextlib
import io
import json
import unittest
from typing import Any
from unittest import mock

from co.client.tests.test_u8co_update_close_gen import (
    _AUTH,
    _K_MAC,
    SECRET,
    _argv,
    _assert_signed,
    _header,
    _run_main,
    _Running,
    make_call,
)
from co.client.u8co_cli import _parser, main
from co.client.u8co_client import SignedRequest, U8CoClient, sign


def _sent(bridge: _Running) -> dict[str, Any]:
    return json.loads(bridge.capture["body"].decode("utf-8"))


class StatusWireTests(unittest.TestCase):
    def test_status_is_signed_post_without_credentials(self) -> None:
        with _Running() as bridge:
            payload = U8CoClient(bridge.base_url, SECRET, timeout=5).compat_status()
            captured = bridge.capture
        self.assertTrue(payload["ok"])
        self.assertEqual(captured["path"], "/u8co/v1/compat/status")
        self.assertEqual(captured["body"], b"{}")
        signed = SignedRequest(
            "POST",
            captured["path"],
            captured["body"],
            _header(captured["headers"], "X-U8co-Ts") or "",
            _header(captured["headers"], "X-U8co-Nonce") or "",
        )
        self.assertEqual(_header(captured["headers"], "X-U8co-Sig"), sign(_K_MAC, signed))
        self.assertNotIn(b"password", captured["body"])

    def test_detail_is_sent_only_when_true(self) -> None:
        with _Running() as bridge:
            client = U8CoClient(bridge.base_url, SECRET, timeout=5)
            client.compat_status(detail=True)
            self.assertEqual(bridge.capture["body"], b'{"detail":true}')
            client.compat_status(detail=False)
            self.assertEqual(bridge.capture["body"], b"{}")

    def test_detail_must_be_a_boolean(self) -> None:
        client = U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=1)
        for bad in (1, "true", None):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                client.compat_status(bad)  # type: ignore[arg-type]


class CheckWireTests(unittest.TestCase):
    def test_check_is_a_login_read_with_the_common_fields(self) -> None:
        with _Running() as bridge:
            U8CoClient(bridge.base_url, SECRET, timeout=5).compat_check(make_call())
            _assert_signed(self, bridge.capture)
            self.assertEqual(bridge.capture["path"], "/u8co/v1/compat/check")
            self.assertEqual(list(_sent(bridge)), _AUTH)


class CliTests(unittest.TestCase):
    def test_parse_status_and_check(self) -> None:
        parsed = _parser().parse_args(["compat", "status", "--base-url", "http://127.0.0.1/u8co", "--detail"])
        self.assertEqual((parsed.command, parsed.compat_command, parsed.detail), ("compat", "status", True))
        self.assertFalse(hasattr(parsed, "acc"))
        checked = _parser().parse_args(["compat", *_argv("check")])
        self.assertEqual((checked.compat_command, checked.acc, checked.year), ("check", "801", "2026"))
        with contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit):
                _parser().parse_args(["compat"])
            with self.assertRaises(SystemExit):
                _parser().parse_args(["compat", "check"])

    def test_status_does_not_read_a_password(self) -> None:
        stdout = io.StringIO()
        asked: list[int] = []
        seen: list[bool] = []

        def fake_status(_self: U8CoClient, detail: bool = False) -> dict[str, Any]:
            seen.append(detail)
            return {"ok": True, "summary": "ok"}

        def fake_password() -> str:
            asked.append(1)
            return "x"

        with (
            mock.patch("co.client.u8co_cli._secret", return_value=SECRET),
            mock.patch("co.client.u8co_cli._password", fake_password),
            mock.patch("co.client.u8co_cli.U8CoClient.compat_status", fake_status),
            contextlib.redirect_stdout(stdout),
        ):
            code = main(["compat", "status", "--base-url", "http://127.0.0.1/u8co", "--detail"])
        self.assertEqual(code, 0)
        self.assertEqual((asked, seen), ([], [True]))
        self.assertEqual(json.loads(stdout.getvalue())["summary"], "ok")

    def test_check_reads_the_password_and_calls_the_client(self) -> None:
        seen: list[tuple[str, str]] = []

        def fake_check(_self: U8CoClient, call: Any) -> dict[str, Any]:
            seen.append((call.acc, call.year))
            return {"ok": True}

        argv = ["compat", *_argv("check")]
        self.assertEqual(_run_main(argv, "compat_check", fake_check), 0)
        self.assertEqual(seen, [("801", "2026")])


if __name__ == "__main__":
    unittest.main()
