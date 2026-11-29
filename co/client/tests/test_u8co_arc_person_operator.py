"""人员对应操作员 arc_person_operator：正文、预演、幂等键、本地校验和命令行。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_gl_arc import _call
from co.client.tests.test_u8co_update_close_gen import SECRET, _AUTH, _assert_signed, _argv, _run_main, _Running
from co.client.u8co_arc_person_operator import PersonOperator
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_idem import WRITE_ROUTES

_PERSON = "P900011"
_USER = "op002"


class PersonOperatorTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_link_and_unlink_body(self) -> None:
        path, sent = self._send(lambda c: c.arc_person_operator(_call(), PersonOperator(_PERSON, _USER)))
        self.assertEqual(path, "/u8co/v1/archives/person_operator")
        self.assertEqual(list(sent), _AUTH + ["person", "user", "action"])
        self.assertEqual((sent["person"], sent["user"], sent["action"]), (_PERSON, _USER, "link"))
        _path, off = self._send(lambda c: c.arc_person_operator(_call(), PersonOperator(_PERSON, _USER, link=False)))
        self.assertEqual(off["action"], "unlink")

    def test_login_operator_is_not_the_target(self) -> None:
        _path, sent = self._send(lambda c: c.arc_person_operator(_call(), PersonOperator(_PERSON, _USER)))
        self.assertNotEqual(sent["operator"], _USER)

    def test_dry_and_keyed_clients(self) -> None:
        ask = PersonOperator(_PERSON, _USER)
        _path, sent = self._send(lambda c: c.dry().arc_person_operator(_call(), ask))
        self.assertIs(sent["dry_run"], True)
        _path, sent = self._send(lambda c: c.keyed("op-1").arc_person_operator(_call(), ask))
        self.assertEqual(sent["idempotency_key"], "op-1")
        _path, sent = self._send(lambda c: c.arc_person_operator(_call(), ask, idempotency_key="op-2"))
        self.assertEqual(sent["idempotency_key"], "op-2")

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        call = _call()
        bad = (
            (PersonOperator("", _USER), "person"),
            (PersonOperator("P" * 31, _USER), "person"),
            (PersonOperator(_PERSON, ""), "user"),
            (PersonOperator(_PERSON, "o" * 21), "user"),
            (PersonOperator(_PERSON, " op002"), "user"),
            (PersonOperator(_PERSON, "op\n2"), "user"),
            (PersonOperator(_PERSON, _USER, link="link"), "link"),  # type: ignore[arg-type]
        )
        for ask, word in bad:
            with self.subTest(word=word, ask=ask), self.assertRaises(ValueError) as caught:
                client.arc_person_operator(call, ask)
            self.assertIn(word, str(caught.exception))

    def test_route_is_a_write(self) -> None:
        self.assertIn("/v1/archives/person_operator", WRITE_ROUTES)


class CliTests(unittest.TestCase):
    def test_command_takes_dry_run_and_key(self) -> None:
        self.assertIn("arc-person-operator", WRITE_COMMANDS)
        self.assertIn("arc-person-operator", KEY_COMMANDS)
        parsed = _parser().parse_args(
            _argv("arc-person-operator", "--person", _PERSON, "--user", _USER, "--action", "link",
                  "--dry-run", "--idempotency-key", "k1")
        )
        self.assertEqual((parsed.person, parsed.user, parsed.action), (_PERSON, _USER, "link"))
        self.assertTrue(parsed.dry_run)
        self.assertEqual(parsed.idempotency_key, "k1")

    def test_main_wires_the_request(self) -> None:
        seen: dict[str, object] = {}

        def _op(self: U8CoClient, call: U8Call, ask: PersonOperator, **_extra: object) -> dict[str, object]:
            del call
            seen["ask"] = (ask, self._dry)
            return {"ok": True, "person": ask.person, "user": ask.user, "linked": ask.link}

        argv = _argv("arc-person-operator", "--person", _PERSON, "--user", _USER, "--action", "unlink")
        self.assertEqual(_run_main(argv, "arc_person_operator", _op), 0)
        self.assertEqual(seen["ask"], (PersonOperator(_PERSON, _USER, False), False))
        argv = _argv("arc-person-operator", "--person", _PERSON, "--user", _USER, "--action", "link", "--dry-run")
        self.assertEqual(_run_main(argv, "arc_person_operator", _op), 0)
        self.assertEqual(seen["ask"], (PersonOperator(_PERSON, _USER, True), True))


if __name__ == "__main__":
    unittest.main()
