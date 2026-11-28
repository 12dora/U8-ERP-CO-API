"""人员设置 / 取消业务员 arc_person_salesperson：正文、可选键、预演、幂等键、本地校验和命令行。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_gl_arc import _call
from co.client.tests.test_u8co_update_close_gen import SECRET, _AUTH, _assert_signed, _argv, _run_main, _Running
from co.client.u8co_arc_person_sales import PersonSalesperson
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_idem import WRITE_ROUTES

_CODE = "P900011"


class PersonSalespersonTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_minimal_body(self) -> None:
        path, sent = self._send(lambda c: c.arc_person_salesperson(_call(), PersonSalesperson(_CODE, True)))
        self.assertEqual(path, "/u8co/v1/archives/person_salesperson")
        self.assertEqual(list(sent), _AUTH + ["code", "salesperson"])
        self.assertEqual((sent["code"], sent["salesperson"]), (_CODE, True))

    def test_optional_keys_and_idempotency_key(self) -> None:
        ask = PersonSalesperson(_CODE, True, dept="D901", valid_date="2026-10-20", expect=False)
        path, sent = self._send(lambda c: c.arc_person_salesperson(_call(), ask, idempotency_key="sales-1"))
        self.assertEqual(path, "/u8co/v1/archives/person_salesperson")
        self.assertEqual((sent["dept"], sent["valid_date"], sent["expect"]), ("D901", "2026-10-20", False))
        self.assertEqual(sent["idempotency_key"], "sales-1")
        _path, off = self._send(lambda c: c.arc_person_salesperson(_call(), PersonSalesperson(_CODE, False, expect=True)))
        self.assertEqual((off["salesperson"], off["expect"]), (False, True))
        self.assertNotIn("dept", off)

    def test_dry_and_keyed_clients(self) -> None:
        ask = PersonSalesperson(_CODE, True)
        _path, sent = self._send(lambda c: c.dry().arc_person_salesperson(_call(), ask))
        self.assertIs(sent["dry_run"], True)
        _path, sent = self._send(lambda c: c.keyed("sales-2").arc_person_salesperson(_call(), ask))
        self.assertEqual(sent["idempotency_key"], "sales-2")

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        call = _call()
        bad = (
            (PersonSalesperson("", True), "code"),
            (PersonSalesperson("P" * 31, True), "code"),
            (PersonSalesperson(_CODE, 1), "salesperson"),  # type: ignore[arg-type]
            (PersonSalesperson(_CODE, True, dept=""), "dept"),
            (PersonSalesperson(_CODE, True, dept="D" * 13), "dept"),
            (PersonSalesperson(_CODE, True, dept=" D901"), "dept"),
            (PersonSalesperson(_CODE, True, valid_date="2026/10/20"), "valid_date"),
            (PersonSalesperson(_CODE, True, expect="yes"), "expect"),  # type: ignore[arg-type]
            (PersonSalesperson(_CODE, False, dept="D901"), "dept"),
            (PersonSalesperson(_CODE, False, valid_date="2026-10-20"), "valid_date"),
        )
        for ask, word in bad:
            with self.subTest(word=word, ask=ask), self.assertRaises(ValueError) as caught:
                client.arc_person_salesperson(call, ask)
            self.assertIn(word, str(caught.exception))

    def test_route_is_a_write(self) -> None:
        self.assertIn("/v1/archives/person_salesperson", WRITE_ROUTES)


class CliTests(unittest.TestCase):
    def test_command_takes_dry_run_and_key(self) -> None:
        self.assertIn("arc-person-salesperson", WRITE_COMMANDS)
        self.assertIn("arc-person-salesperson", KEY_COMMANDS)
        parsed = _parser().parse_args(
            _argv("arc-person-salesperson", "--code", _CODE, "--salesperson", "true", "--dept", "D901",
                  "--valid-date", "2026-10-20", "--expect", "false", "--dry-run", "--idempotency-key", "k1")
        )
        self.assertEqual((parsed.code, parsed.salesperson, parsed.dept, parsed.valid_date, parsed.expect),
                         (_CODE, "true", "D901", "2026-10-20", "false"))
        self.assertTrue(parsed.dry_run)
        self.assertEqual(parsed.idempotency_key, "k1")

    def test_main_wires_the_request(self) -> None:
        seen: dict[str, object] = {}

        def _op(self: U8CoClient, call: U8Call, ask: PersonSalesperson, **_extra: object) -> dict[str, object]:
            del call
            seen["ask"] = (ask, self._dry)
            return {"ok": True, "archive": "person", "code": ask.code, "salesperson": ask.salesperson, "changed": True}

        argv = _argv("arc-person-salesperson", "--code", _CODE, "--salesperson", "false", "--expect", "true")
        self.assertEqual(_run_main(argv, "arc_person_salesperson", _op), 0)
        self.assertEqual(seen["ask"], (PersonSalesperson(_CODE, False, None, None, True), False))
        argv = _argv("arc-person-salesperson", "--code", _CODE, "--salesperson", "true", "--dry-run")
        self.assertEqual(_run_main(argv, "arc_person_salesperson", _op), 0)
        self.assertEqual(seen["ask"], (PersonSalesperson(_CODE, True), True))


if __name__ == "__main__":
    unittest.main()
