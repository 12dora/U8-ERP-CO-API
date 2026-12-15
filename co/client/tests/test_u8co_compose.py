"""复合写入 transactions（/v1/transactions）与 compose_ref 的客户端单测。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _assert_signed, _Running
from co.client.u8co_client import ComposeStep, U8Call, U8CoClient, compose_ref
from co.client.u8co_idem import WRITE_ROUTES

_STEPS = (
    ComposeStep("vouchers/create", {"type": "sale_order", "head": {"cCusCode": "C900001"}, "lines": [{"cInvCode": "I0001"}]}, "so"),
    {"path": "vouchers/verify", "body": {"type": "sale_order", "action": "verify", "id": compose_ref("so", "id")}},
)


def _call() -> U8Call:
    return U8Call("801", "2026", "op001", PASSWORD, "2026-09-27")


class ComposeClientTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_compose_ref_helper(self) -> None:
        self.assertEqual(compose_ref("so", "id"), {"$ref": "so.id"})
        self.assertEqual(compose_ref("so_1", "lines[0].autoid"), {"$ref": "so_1.lines[0].autoid"})
        for bad_step, bad_path in (("Bad", "id"), ("1a", "id"), ("so", ""), ("so", ".id"), ("so", "id.")):
            with self.assertRaises(ValueError):
                compose_ref(bad_step, bad_path)

    def test_transactions_wire_body_and_write_route(self) -> None:
        self.assertIn("/v1/transactions", WRITE_ROUTES)
        path, sent = self._send(lambda client: client.transactions(_call(), _STEPS))
        self.assertEqual(path, "/u8co/v1/transactions")
        self.assertEqual(list(sent), _AUTH + ["steps"])
        self.assertEqual(
            sent["steps"],
            [
                {"path": "vouchers/create", "body": _STEPS[0].body, "as": "so"},
                {"path": "vouchers/verify", "body": {"type": "sale_order", "action": "verify", "id": {"$ref": "so.id"}}},
            ],
        )

    def test_transactions_supports_keyed_and_dry_clients(self) -> None:
        _path, sent = self._send(lambda client: client.transactions(_call(), _STEPS, idempotency_key="cmp-1"))
        self.assertEqual(sent["idempotency_key"], "cmp-1")
        _path, sent = self._send(lambda client: client.keyed("cmp-2").transactions(_call(), _STEPS))
        self.assertEqual(sent["idempotency_key"], "cmp-2")
        _path, sent = self._send(lambda client: client.dry().transactions(_call(), _STEPS))
        self.assertIs(sent["dry_run"], True)

    def test_transactions_local_validation(self) -> None:
        client = U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=5)
        bad_cases = (
            [],
            [{"path": "vouchers/verify", "body": {}}] * 21,
            [{"path": "transactions", "body": {}}],
            [{"path": "vouchers/create", "as": "s", "body": {}}, {"path": "vouchers/verify", "as": "s", "body": {}}],
            [{"path": "vouchers/create", "body": {"acc": "801"}}],
            [{"path": "vouchers/create", "body": {"dry_run": True}}],
        )
        for bad in bad_cases:
            with self.assertRaises(ValueError):
                client.transactions(_call(), bad)


if __name__ == "__main__":
    unittest.main()
