"""销售发票行税额拆分修正 voucher_tax_fix：正文、预演、幂等键、本地校验和命令行。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import os
import tempfile
import unittest
from decimal import Decimal
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import PASSWORD, SECRET, _AUTH, _assert_signed, _argv, _run_main, _Running
from co.client.u8co_cli import _parser
from co.client.u8co_cli_assist import KEY_COMMANDS, WRITE_COMMANDS
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_idem import WRITE_ROUTES
from co.client.u8co_tax_fix import TaxFix, TaxFixLine

_ID = 1000000001
_LINES = (TaxFixLine(900000011, 100.01, 100), TaxFixLine(900000012, Decimal("50.5"), Decimal("50.49")))
_SENT = [
    {"id": 900000011, "imoney": 100.01, "expect": {"imoney": 100}},
    {"id": 900000012, "imoney": 50.5, "expect": {"imoney": 50.49}},
]


def _call(doc_id: int | None = _ID) -> U8Call:
    return U8Call("801", "2026", "op001", PASSWORD, "2026-09-27", doc_id)


def _fix(lines: Any = _LINES, kind: str = "sale_invoice") -> TaxFix:
    return TaxFix(kind, lines)


class TaxFixTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_full_body(self) -> None:
        path, sent = self._send(lambda client: client.voucher_tax_fix(_call(), _fix()))
        self.assertEqual(path, "/u8co/v1/vouchers/tax_fix")
        self.assertEqual(list(sent), _AUTH + ["type", "id", "lines"])
        self.assertEqual((sent["type"], sent["id"]), ("sale_invoice", _ID))
        self.assertEqual(sent["lines"], _SENT)

    def test_dry_and_keyed_clients(self) -> None:
        _path, sent = self._send(lambda client: client.dry().voucher_tax_fix(_call(), _fix()))
        self.assertIs(sent["dry_run"], True)
        _path, sent = self._send(lambda client: client.keyed("fix-1").voucher_tax_fix(_call(), _fix()))
        self.assertEqual(sent["idempotency_key"], "fix-1")
        _path, sent = self._send(lambda client: client.voucher_tax_fix(_call(), _fix(), idempotency_key="fix-2"))
        self.assertEqual(sent["idempotency_key"], "fix-2")

    def test_rejects_bad_requests(self) -> None:
        client = U8CoClient("http://127.0.0.1/u8co", SECRET, timeout=5)
        one = TaxFixLine(5, 1, 1)
        bad = (
            (_call(None), _fix(), "id"),
            (_call(), _fix(kind="dispatch"), "type"),
            (_call(), _fix(()), "lines"),
            (_call(), _fix("x"), "lines"),
            (_call(), _fix((one,) * 201), "lines"),
            (_call(), _fix(({"id": 5},)), "lines.0"),
            (_call(), _fix((TaxFixLine(0, 1, 1),)), "lines.0.id"),
            (_call(), _fix((TaxFixLine(True, 1, 1),)), "lines.0.id"),
            (_call(), _fix((one, TaxFixLine(5, 2, 2))), "重复"),
            (_call(), _fix((TaxFixLine(5, 1.005, 1),)), "lines.0.imoney"),
            (_call(), _fix((TaxFixLine(5, "1", 1),)), "lines.0.imoney"),
            (_call(), _fix((TaxFixLine(5, True, 1),)), "lines.0.imoney"),
            (_call(), _fix((TaxFixLine(5, float("nan"), 1),)), "lines.0.imoney"),
            (_call(), _fix((TaxFixLine(5, 1, Decimal("1E+13")),)), "lines.0.expect.imoney"),
        )
        for call, fix, word in bad:
            with self.subTest(word=word), self.assertRaises(ValueError) as caught:
                client.voucher_tax_fix(call, fix)
            self.assertIn(word, str(caught.exception))

    def test_route_is_a_write(self) -> None:
        self.assertIn("/v1/vouchers/tax_fix", WRITE_ROUTES)


class CliTests(unittest.TestCase):
    def _file(self, data: object) -> str:
        handle = tempfile.NamedTemporaryFile("w", suffix=".json", delete=False, encoding="utf-8")
        self.addCleanup(os.unlink, handle.name)
        with handle:
            json.dump(data, handle)
        return handle.name

    def _run(self, path: str, *extra: str) -> tuple[int, dict[str, Any]]:
        seen: dict[str, Any] = {}

        def _op(self: U8CoClient, call: U8Call, fix: TaxFix, **kw: object) -> dict[str, object]:
            del kw
            seen.update(call=call, fix=fix, dry=self._dry)
            return {"ok": True, "changed": True}

        argv = _argv("voucher-tax-fix", "--type", "sale_invoice", "--id", str(_ID), "--file", path, *extra)
        return _run_main(argv, "voucher_tax_fix", _op), seen

    def test_command_takes_dry_run_and_key(self) -> None:
        self.assertIn("voucher-tax-fix", WRITE_COMMANDS)
        self.assertIn("voucher-tax-fix", KEY_COMMANDS)
        parsed = _parser().parse_args(
            _argv("voucher-tax-fix", "--type", "sale_invoice", "--id", "7", "--file", "x.json", "--dry-run",
                  "--idempotency-key", "k1")
        )
        self.assertEqual((parsed.type, parsed.id, parsed.file), ("sale_invoice", 7, "x.json"))
        self.assertTrue(parsed.dry_run)
        self.assertEqual(parsed.idempotency_key, "k1")

    def test_type_is_limited_to_sale_invoice(self) -> None:
        with self.assertRaises(SystemExit):
            _parser().parse_args(_argv("voucher-tax-fix", "--type", "dispatch", "--id", "7", "--file", "x.json"))

    def test_main_builds_the_fix(self) -> None:
        code, seen = self._run(self._file(_SENT), "--dry-run")
        self.assertEqual(code, 0)
        self.assertEqual(seen["fix"].kind, "sale_invoice")
        self.assertEqual([(line.id, line.imoney, line.expect) for line in seen["fix"].lines],
                         [(900000011, 100.01, 100), (900000012, 50.5, 50.49)])
        self.assertEqual(seen["call"].doc_id, _ID)
        self.assertTrue(seen["dry"])

    def test_bad_files_stop(self) -> None:
        for data in ({"id": 1}, [{"id": 1, "imoney": 1}], [{"id": 1, "imoney": 1, "expect": {"itax": 1}}]):
            with self.subTest(data=data), self.assertRaises(SystemExit):
                self._run(self._file(data))
