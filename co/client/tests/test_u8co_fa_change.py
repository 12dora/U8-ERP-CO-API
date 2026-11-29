"""固定资产变动单新增（/v1/fa/changes/create）的请求正文、预演、幂等键和命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import _AUTH, SECRET, _argv, _assert_signed, make_call, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_cli_fa_change import _ask
from co.client.u8co_client import U8CoClient
from co.client.u8co_fa_change import FaChangeAsk
from co.client.u8co_idem import WRITE_ROUTES


class FaChangeClientTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[dict[str, Any], dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        return sent, captured

    def test_amount_wire_body_minimal(self) -> None:
        ask = FaChangeAsk(change_type=1, reason="示例原值增加", card="00001", value="0.01")
        sent, captured = self._send(lambda client: client.fa_change_create(make_call(), ask))
        self.assertEqual(captured["path"], "/u8co/v1/fa/changes/create")
        self.assertEqual(list(sent), _AUTH + ["card", "change_type", "value", "reason"])
        self.assertEqual(sent["value"], "0.01")

    def test_full_wire_body_with_key(self) -> None:
        ask = FaChangeAsk(
            change_type=2, reason="示例", asset_no="A900001", value="10", site_after="示例库", handler="op001",
            currency="USD", exchange_rate=6.5,
        )
        sent, _captured = self._send(lambda client: client.fa_change_create(make_call(), ask, idempotency_key="fa-1"))
        keys = ["asset_no", "change_type", "value", "reason", "site_after", "handler", "currency", "exchange_rate"]
        self.assertEqual(list(sent), _AUTH + keys + ["idempotency_key"])

    def test_dry_and_other_types(self) -> None:
        ask = FaChangeAsk(change_type=11, reason="示例减值", card="00001", value="5")
        sent, _captured = self._send(lambda client: client.dry().fa_change_create(make_call(), ask))
        self.assertIs(sent["dry_run"], True)
        self.assertEqual((sent["change_type"], sent["value"]), (11, "5"))
        # 其余类型照常带上（桥回 409）；没给 value 也不在客户端拦。
        other = FaChangeAsk(change_type=3, reason="示例转移", card="00001")
        sent, _captured = self._send(lambda client: client.fa_change_create(make_call(), other))
        self.assertEqual(list(sent), _AUTH + ["card", "change_type", "reason"])

    def test_value_by_type(self) -> None:
        good = ((4, "1002"), (5, "0"), (6, "61"), (7, "1"), (8, "1001"), (9, "500.01"), (10, "10"))
        for kind, value in good:
            ask = FaChangeAsk(change_type=kind, reason="示例", card="00001", value=value)
            sent, _captured = self._send(lambda client, ask=ask: client.fa_change_create(make_call(), ask))
            self.assertEqual((sent["change_type"], sent["value"]), (kind, value))

    def test_work_fields_for_method_change(self) -> None:
        ask = FaChangeAsk(change_type=7, reason="示例", card="00001", value="4", work_total=1000, work_unit="小时", work_done="10")
        sent, _captured = self._send(lambda client: client.fa_change_create(make_call(), ask))
        self.assertEqual(list(sent), _AUTH + ["card", "change_type", "value", "reason", "work_total", "work_unit", "work_done"])
        self.assertEqual((sent["work_total"], sent["work_unit"], sent["work_done"]), (1000, "小时", "10"))
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        bad = (
            (FaChangeAsk(change_type=8, reason="r", card="1", value="1001", work_unit="小时"), "work_unit"),
            (FaChangeAsk(change_type=8, reason="r", card="1", value="1001", work_total=1001), "work_total"),
            (FaChangeAsk(change_type=1, reason="r", card="1", value="1", work_done=0), "work_done"),
            (FaChangeAsk(change_type=7, reason="r", card="1", value="4", work_total=0, work_unit="h"), "大于 0"),
            (FaChangeAsk(change_type=7, reason="r", card="1", value="4", work_total="1.234", work_unit="h"), "2 位小数"),
            (FaChangeAsk(change_type=7, reason="r", card="1", value="4", work_total=1, work_done=-1), "不小于 0"),
            (FaChangeAsk(change_type=8, reason="r", card="1", value="0"), "大于 0"),
        )
        for ask, word in bad:
            with self.subTest(ask=ask), self.assertRaises(ValueError) as caught:
                client.fa_change_create(make_call(), ask)
            self.assertIn(word, str(caught.exception))

    def test_rejects_bad_values_by_type(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        bad = (
            (4, "", "value"), (4, "1<2", "编码"), (7, "1" * 21, "编码"), (10, "类别", "编码"), (5, "-1", "不小于 0"),
            (9, "0.001", "2 位小数"), (6, "0", "1 到 999"), (6, "1000", "1 到 999"), (6, "1.5", "1 到 999"),
        )
        for kind, value, word in bad:
            ask = FaChangeAsk(change_type=kind, reason="r", card="1", value=value)
            with self.subTest(kind=kind, value=value), self.assertRaises(ValueError) as caught:
                client.fa_change_create(make_call(), ask)
            self.assertIn(word, str(caught.exception))

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        bad = (
            (FaChangeAsk(change_type=1, reason="r", value="1"), "card"),
            (FaChangeAsk(change_type=1, reason="r", card="1", asset_no="2", value="1"), "card"),
            (FaChangeAsk(change_type=0, reason="r", card="1", value="1"), "change_type"),
            (FaChangeAsk(change_type=14, reason="r", card="1", value="1"), "change_type"),
            (FaChangeAsk(change_type=1, reason="r", card="1"), "value"),
            (FaChangeAsk(change_type=1, reason="r", card="1", value="0"), "大于 0"),
            (FaChangeAsk(change_type=2, reason="r", card="1", value="1.234"), "2 位小数"),
            (FaChangeAsk(change_type=11, reason="r", card="1", value="x"), "大于 0"),
            (FaChangeAsk(change_type=1, reason="", card="1", value="1"), "reason"),
            (FaChangeAsk(change_type=1, reason="r", card="1", value="1", exchange_rate=2), "currency"),
        )
        for ask, word in bad:
            with self.subTest(ask=ask), self.assertRaises(ValueError) as caught:
                client.fa_change_create(make_call(), ask)
            self.assertIn(word, str(caught.exception))

    def test_route_and_command_are_registered(self) -> None:
        self.assertIn("/v1/fa/changes/create", WRITE_ROUTES)
        self.assertIn("fa-change", WRITE_COMMANDS)
        self.assertIn("fa-change", KEY_COMMANDS)

    def test_cli_parses(self) -> None:
        parsed = _parser().parse_args(
            _argv("fa-change", "--card", "00001", "--change-type", "11", "--value", "5", "--reason", "减值", "--dry-run")
        )
        ask = _ask(parsed)
        self.assertEqual((ask.card, ask.change_type, ask.value, ask.reason), ("00001", 11, "5", "减值"))
        self.assertTrue(parsed.dry_run)
        parsed = _parser().parse_args(
            _argv("fa-change", "--asset-no", "A1", "--change-type", "1", "--value", "0.01", "--reason", "增加")
        )
        self.assertEqual((_ask(parsed).asset_no, _ask(parsed).value), ("A1", "0.01"))
        parsed = _parser().parse_args(
            _argv("fa-change", "--card", "1", "--change-type", "7", "--value", "4", "--reason", "改工作量法",
                  "--work-total", "1000", "--work-unit", "小时", "--work-done", "10")
        )
        ask = _ask(parsed)
        self.assertEqual((ask.work_total, ask.work_unit, ask.work_done), ("1000", "小时", "10"))


if __name__ == "__main__":
    unittest.main()
