"""销售发票按行摘要（arap_voucher_digest）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import arap_voucher_digest as avd
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.arap_voucher_digest_sql import line_digest_sql, voucher_digest_samples
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("ar-voucher-line-digests", "s")
_STEP = Step("custom")
_INV = 31
_PZ = "AR0000000000042"
_W = "销售 示例客户"
_REDO = "/v1/arap/voucher/redo"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: dict[str, list]) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        return self.answers[route].pop(0)


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:80])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-09-28", bag={})


def _lines(digests: tuple[str, ...], split: bool) -> list[dict]:
    rows = [{"entry": 1, "account": "112201", "debit": 2.0, "credit": 0, "digest": digests[0], "customer": "C900001"}]
    if split:
        rows.append({"entry": 2, "account": "600101", "debit": 0, "credit": 0.88, "digest": digests[1], "item": "INV001"})
        rows.append({"entry": 3, "account": "600101", "debit": 0, "credit": 0.88, "digest": digests[2], "item": "INV001"})
    else:
        rows.append({"entry": 2, "account": "600101", "debit": 0, "credit": 1.76, "digest": digests[1], "item": "INV001"})
    rows.append({"entry": len(rows) + 1, "account": "222101", "debit": 0, "credit": 0.24, "digest": digests[0]})
    return rows


def _income(split: bool) -> list[dict]:
    return [{"line_id": 101, "entry": 2}, {"line_id": 102, "entry": 3 if split else 2}]


def _readback(*digests: str) -> str:
    return "".join(f"ROW:{n}|{digest}\n" for n, digest in enumerate(digests, start=1))


def _base_calls() -> dict[str, list]:
    return {
        "/v1/vouchers/create": [{"ok": True, "id": 11}],
        "/v1/vouchers/generate": [{"ok": True, "id": 21}, {"ok": True, "id": 22}, {"ok": True, "id": _INV}],
        "/v1/vouchers/verify": [{"ok": True}] * 12,
        "/v1/vouchers/delete": [{"ok": True, "deleted": True}] * 4,
        "/v1/arap/voucher/delete": [{"ok": True, "deleted": True}],
    }


def _base_sql() -> list[tuple[str, list[str]]]:
    return [
        ("JOIN dbo.Warehouse AS w2", ["ROW:C900001|01|D901|P900001|INV001|01|02\n"]),
        ("SO_SODetails", ["ROW:1001\n", "ROW:1001\n"]),
        ("DispatchLists", ["ROW:2001\n", "ROW:2002\n"]),
        ("ORDER BY b.AutoID", ["ROW:101|01\nROW:102|02\n"]),
    ]


def _voucher_client(written: dict | None = None) -> _Replay:
    plan = {"lines": _lines((avd._WHOLE, avd._DA, avd._DB), True), "income_lines": _income(True)}
    made = {"ok": True, "pz_id": _PZ, "lines": _lines((avd._WHOLE, avd._DA, avd._DB), True), "income_lines": _income(True)}
    calls = _base_calls()
    calls["/v1/arap/voucher"] = [{"ok": True, "dry_run": True, "detail": {"voucher": plan}}, written or made]
    return _Replay(calls)


def _voucher_sql(readback: str) -> _Sql:
    return _Sql([*_base_sql(), ("ISNULL(g.cdigest, N'') AS v", [readback]), ("d.cPZid = N'", ["ROW:0\n"])])


def _redo_client() -> _Replay:
    made = {"ok": True, "pz_id": _PZ, "voucher": {"no": 5}, "lines": _lines((_W, _W), False), "income_lines": _income(False)}
    after = [{"inid": row["entry"], "digest": row["digest"]} for row in _lines((_W, avd._RA, _W), True)]
    dry = {"ok": True, "dry_run": True, "rows_hash": "a" * 64, "after": after, "income_lines": _income(True)}
    first = {"ok": True, "after_hash": "b" * 64, "income_lines": _income(True), "reset_digest_lines": []}
    again = {"ok": True, "after_hash": "c" * 64, "income_lines": _income(True), "reset_digest_lines": []}
    third = {"ok": True, "after_hash": "d" * 64, "income_lines": _income(True), "reset_digest_lines": []}
    calls = _base_calls()
    calls["/v1/arap/voucher"] = [made]
    calls[_REDO] = [dry, first, again, third]
    return _Replay(calls)


def _redo_sql(second: str, third: str = _readback(avd._RW, avd._RA, avd._RB, avd._RW)) -> _Sql:
    return _Sql([
        *_base_sql(),
        ("MAX(g.ino_id)", ["ROW:2026|9|转|5\n"] * 4),
        ("ISNULL(SUM(g.md), 0)", ["ROW:2.00|2.00|12345\n"] * 4),
        ("CHECKSUM_AGG", ["ROW:1|3|7|41\n"] * 2),
        ("bCusSupInput", ["ROW:0\n"] * 3),
        ("ISNULL(g.cdigest, N'') AS v", [_readback(_W, avd._RA, _W, _W), second, third]),
        ("d.cPZid = N'", ["ROW:0\n"]),
    ])


def _run(client: _Replay, sql: _Sql, op) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return op(_env(client), _SPEC, _STEP)


class VoucherDigestTests(unittest.TestCase):
    def test_registered_with_tags(self) -> None:
        names = known_names()
        cases = avd.voucher_digest_cases()
        self.assertEqual([case.name for case in cases], ["ar-voucher-line-digests", "ar-voucher-line-digests-redo"])
        for case in cases:
            self.assertEqual(names.count(case.name), 1)
            self.assertTrue(ops_run.has_op(case.steps[0].sql_name))
            self.assertTrue({"gl", "new:gl:转", "new:sale_invoice"} <= auto_tags(case))
        self.assertIn(_REDO, cases[1].routes)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in voucher_digest_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            line_digest_sql("GL1")

    def test_no_stock_is_na(self) -> None:
        for op in (avd.voucher_digest, avd.voucher_digest_redo):
            status, detail = _run(_Replay({}), _Sql([("JOIN dbo.Warehouse AS w2", [""])]), op)
            self.assertEqual(status, "N/A")
            self.assertIn("两个", detail)

    def test_voucher_per_line_digests(self) -> None:
        client = _voucher_client()
        status, detail = _run(client, _voucher_sql(_readback(avd._WHOLE, avd._DA, avd._DB, avd._WHOLE)), avd.voucher_digest)
        self.assertEqual(status, "PASS", detail)
        sent = [fields for route, fields in client.calls if route == "/v1/arap/voucher"]
        self.assertEqual([body.get("dry_run") for body in sent], [True, None])
        self.assertEqual(sent[1]["line_digests"], {"101": avd._DA, "102": avd._DB})
        self.assertEqual(sent[1]["digest"], avd._WHOLE)
        self.assertIn("/v1/arap/voucher/delete", [route for route, _f in client.calls])

    def test_voucher_readback_mismatch_fails(self) -> None:
        sql = _voucher_sql(_readback(avd._WHOLE, avd._DA, avd._DA, avd._WHOLE))
        status, detail = _run(_voucher_client(), sql, avd.voucher_digest)
        self.assertEqual(status, "FAIL")
        self.assertIn("第 3 行摘要", detail)

    def test_voucher_merged_lines_fail(self) -> None:
        merged = {"ok": True, "pz_id": _PZ, "lines": _lines((avd._WHOLE, avd._DA, avd._DB), True), "income_lines": _income(False)}
        status, detail = _run(_voucher_client(merged), _voucher_sql(_readback(avd._WHOLE)), avd.voucher_digest)
        self.assertEqual(status, "FAIL")
        self.assertIn("应分开", detail)

    def test_redo_keeps_the_earlier_line(self) -> None:
        client = _redo_client()
        status, detail = _run(client, _redo_sql(_readback(_W, avd._RA, avd._RB, _W)), avd.voucher_digest_redo)
        self.assertEqual(status, "PASS", detail)
        sent = [fields for route, fields in client.calls if route == _REDO]
        self.assertEqual([body.get("line_digests") for body in sent], [{"101": avd._RA}, {"101": avd._RA}, {"102": avd._RB}, None])
        self.assertEqual([body.get("dry_run") for body in sent], [True, None, None, None])
        self.assertEqual(sent[1]["expect"], {"rows_hash": "a" * 64})
        self.assertEqual(sent[2]["expect"], {"rows_hash": "b" * 64})
        self.assertEqual((sent[3]["digest"], sent[3]["expect"]), (avd._RW, {"rows_hash": "c" * 64}))

    def test_redo_digest_only_collapsing_fails(self) -> None:
        sql = _redo_sql(_readback(_W, avd._RA, avd._RB, _W), _readback(avd._RW, avd._RW, avd._RW, avd._RW))
        status, detail = _run(_redo_client(), sql, avd.voucher_digest_redo)
        self.assertEqual(status, "FAIL")
        self.assertIn("按行摘要应保留", detail)

    def test_redo_reset_digest_lines_fail(self) -> None:
        client = _redo_client()
        client.answers[_REDO][2]["reset_digest_lines"] = [101]
        status, detail = _run(client, _redo_sql(_readback(_W, avd._RA, avd._RB, _W)), avd.voucher_digest_redo)
        self.assertEqual(status, "FAIL")
        self.assertIn("reset_digest_lines", detail)

    def test_redo_sends_quantities_one_and_two(self) -> None:
        client = _redo_client()
        _run(client, _redo_sql(_readback(_W, avd._RA, avd._RB, _W)), avd.voucher_digest_redo)
        invoice = [fields for route, fields in client.calls if route == "/v1/vouchers/generate"][-1]
        self.assertEqual([src["lines"][0]["quantity"] for src in invoice["sources"]], [1, 2])

    def test_redo_lost_line_digest_fails(self) -> None:
        status, detail = _run(_redo_client(), _redo_sql(_readback(_W, _W, avd._RB, _W)), avd.voucher_digest_redo)
        self.assertEqual(status, "FAIL")
        self.assertIn("A 行应沿用", detail)


if __name__ == "__main__":
    unittest.main()
