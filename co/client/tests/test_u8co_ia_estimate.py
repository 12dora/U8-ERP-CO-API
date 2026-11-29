"""存货核算暂估成本录入（/v1/ia/estimate_cost）的请求正文、预演、幂等键和命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from decimal import Decimal
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import _AUTH, SECRET, _argv, _assert_signed, make_call, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_client import U8CoClient
from co.client.u8co_ia_estimate import IaEstimateLine
from co.client.u8co_idem import WRITE_ROUTES


class IaEstimateClientTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[dict[str, Any], dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        return sent, captured

    def test_wire_body_minimal(self) -> None:
        lines = (IaEstimateLine(9, "7.89825"), IaEstimateLine(3, Decimal("2.50"), 10.5))
        sent, captured = self._send(lambda client: client.ia_estimate_cost(make_call(), lines))
        self.assertEqual(captured["path"], "/u8co/v1/ia/estimate_cost")
        self.assertEqual(list(sent), _AUTH + ["lines"])
        self.assertEqual(sent["lines"][0], {"inbound_line": 9, "unit_cost": "7.89825"})
        self.assertEqual(sent["lines"][1], {"inbound_line": 3, "unit_cost": "2.50", "amount": "10.5"})

    def test_expect_key_and_dry(self) -> None:
        lines = (IaEstimateLine(9, 1),)
        expect = (IaEstimateLine(9),)
        sent, _captured = self._send(
            lambda client: client.dry().ia_estimate_cost(make_call(), lines, expect, idempotency_key=None)
        )
        self.assertIs(sent["dry_run"], True)
        self.assertEqual(sent["expect"], [{"inbound_line": 9}])
        sent, _captured = self._send(lambda client: client.ia_estimate_cost(make_call(), lines, idempotency_key="ie-1"))
        self.assertEqual(sent["idempotency_key"], "ie-1")

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        one = IaEstimateLine(1, 1)
        bad = (
            ((), (), "lines"),
            ((IaEstimateLine(1, 1), IaEstimateLine(1, 2)), (), "重复"),
            ((IaEstimateLine(0, 1),), (), "inbound_line"),
            ((IaEstimateLine(1, None),), (), "unit_cost"),
            ((IaEstimateLine(1, -1),), (), "unit_cost"),
            ((IaEstimateLine(1, "1e3"),), (), "unit_cost"),
            ((IaEstimateLine(1, "1.12345678901"),), (), "小数"),
            ((IaEstimateLine(1, True),), (), "unit_cost"),
            ((IaEstimateLine(1, 1, "1.00001"),), (), "amount"),
            ((one,), (IaEstimateLine(2),), "expect"),
            ((one,), (IaEstimateLine(1), IaEstimateLine(1)), "expect"),
        )
        for lines, expect, word in bad:
            with self.subTest(lines=lines), self.assertRaises(ValueError) as caught:
                client.ia_estimate_cost(make_call(), lines, expect)
            self.assertIn(word, str(caught.exception))

    def test_route_and_command_are_registered(self) -> None:
        self.assertIn("/v1/ia/estimate_cost", WRITE_ROUTES)
        self.assertIn("ia-estimate-cost", WRITE_COMMANDS)
        self.assertIn("ia-estimate-cost", KEY_COMMANDS)

    def test_cli_parses_lines(self) -> None:
        parsed = _parser().parse_args(
            _argv(
                "ia-estimate-cost", "--line", "9=7.89825", "--line", "3=2:10.5", "--expect", "3=", "--dry-run",
            )
        )
        self.assertEqual(parsed.line, ["9=7.89825", "3=2:10.5"])
        self.assertEqual(parsed.expect, ["3="])
        self.assertTrue(parsed.dry_run)
