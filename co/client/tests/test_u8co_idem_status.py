"""幂等键执行判定 idempotency_status：请求体、caller、route 的本地校验。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from typing import Any

from co.client.tests.test_u8co_update_close_gen import _AUTH, SECRET, make_call, _Running
from co.client.u8co_client import U8CoClient
from co.client.u8co_idem_status import status_fields


def _sent(bridge: _Running) -> dict[str, Any]:
    return json.loads(bridge.capture["body"].decode("utf-8"))


class IdemStatusTests(unittest.TestCase):
    def test_wire_body(self) -> None:
        with _Running() as bridge:
            U8CoClient(bridge.base_url, SECRET, timeout=5).idempotency_status(make_call(), "k-1", "/v1/vouchers/create")
            sent = _sent(bridge)
            self.assertEqual(bridge.capture["path"], "/u8co/v1/idempotency/status")
            self.assertEqual(list(sent), _AUTH + ["idempotency_key", "route"])
            self.assertEqual(sent["idempotency_key"], "k-1")
            self.assertEqual(sent["route"], "/u8co/v1/vouchers/create")

    def test_caller_and_route(self) -> None:
        fields = status_fields(make_call(), "k", "/v1/vouchers/create", "app-1")
        self.assertEqual((fields["caller"], fields["route"]), ("app-1", "/u8co/v1/vouchers/create"))
        self.assertNotIn("caller", status_fields(make_call(), "k", "/u8co/v1/vouchers/create"))
        for caller in ("", "x" * 201):
            with self.subTest(caller=caller), self.assertRaises(ValueError):
                status_fields(make_call(), "k", "/v1/vouchers/create", caller)
        for bad in ("bad key", "", "k" * 129):
            with self.subTest(key=bad), self.assertRaises(ValueError):
                status_fields(make_call(), bad, "/v1/vouchers/create")

    def test_route_is_a_write_route(self) -> None:
        # route 必填（台账没有行时桥据它查当时的幂等记录）；读路由、空串都不行。
        for bad in ("/v1/vouchers/load", ""):
            with self.subTest(route=bad), self.assertRaises(ValueError):
                status_fields(make_call(), "k", bad)


if __name__ == "__main__":
    unittest.main()
