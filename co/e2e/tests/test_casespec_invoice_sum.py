"""蓝字销售发票指定价税合计 isum（invoice_sum）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec import invoice_sum as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.invoice_sum_sql import cols_sql, defines_sql, invoice_sum_samples, money_sql
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_GEN = "/v1/vouchers/generate"
_PICK = "ROW:C1|ST|D1|P1|I1|W1\n"
# 2 × 1 × 1.003 = 2.006 → 2.01；含税单价 1.005，1.78 + 0.23 = 2.01。
_MONEY = "ROW:2.000000|2.010000|1.005000|1.780000|0.230000\n"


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
        got = self.answers[route].pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _client() -> _Replay:
    gens = [_ok(id=2), U8CoError(400, "bad_request", "isum 最多 2 位小数"), _ok(dry_run=True), _ok(id=9, lines=1)]
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        "/v1/vouchers/verify": [_ok() for _ in range(4)],
        _GEN: gens,
        "/v1/vouchers/delete": [_ok(deleted=True) for _ in range(3)],
    })


def _sql(kinds: str = "n|i|t|t", money: str = _MONEY, defines: str = "ROW:1.500000|2|3|E2ESABCD\n",
         after: str = "2.0000") -> _Sql:
    return _Sql([
        ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
        ("MIN(d.iSOsID)", ["ROW:31\n"]),
        ("MIN(x.iDLsID)", ["ROW:41\n"]),
        ("d.iTaxUnitPrice", ["ROW:1.000000\n"]),
        ("sys.columns", [f"ROW:{kinds}\n"]),
        ("d.iSettleQuantity", ["ROW:0.0000\n"] * 4 + [f"ROW:{after}\n", "ROW:0.0000\n"]),
        ("WHERE b.iDLsID = 41", ["ROW:0\n"] * 3),
        ("b.iTaxUnitPrice", [money]),
        ("extradefine AS", [defines]),
        ("FROM dbo.SaleBillVouch AS h WHERE h.SBVID", ["ROW:0\n"]),
    ])


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(m.os, "urandom", return_value=bytes((0xAB, 0xCD))):
        return m.sale_invoice_sum(_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_and_routes(self) -> None:
        (spec,) = m.invoice_sum_cases()
        self.assertEqual(spec.name, "sale-invoice-sum")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(spec.requires_login)
        self.assertIn(_GEN, spec.routes)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("w:sale_invoice", spec.tags)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in invoice_sum_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertIn("SaleBillVouch_extradefine", cols_sql())
        self.assertIn("y.chdefine1", defines_sql("7", ("cbdefine2",), True))
        self.assertNotIn("y.chdefine1", defines_sql("7", ("cbdefine2",), False))
        self.assertNotIn("SaleBillVouchs_extradefine", defines_sql("7", (), True))
        calls = (
            lambda: money_sql("0"),
            lambda: money_sql("1 OR 1=1"),
            lambda: defines_sql("7", ("cbdefine7",), False),
            lambda: defines_sql("7", ("cbdefine1; --",), False),
        )
        for call in calls:
            with self.assertRaises(ValueError):
                call()


class ReplayTests(unittest.TestCase):
    def test_pass_with_all_columns(self) -> None:
        client = _client()
        status, note = _run(client, _sql())
        self.assertEqual(status, "PASS", note)
        self.assertIn("价税合计 2.01", note)
        gens = [fields for route, fields in client.calls if route == _GEN]
        self.assertEqual(gens[1]["lines"][0]["isum"], 1.005)
        self.assertIs(gens[2]["dry_run"], True)
        real = gens[3]
        self.assertEqual(real["id"], 2)
        want = {"source_line_id": 41, "quantity": 2, "isum": 2.01, "cbdefine1": 1.5, "cbdefine2": 2, "cbdefine3": 3}
        self.assertEqual(real["lines"], [want])
        self.assertEqual(real["head"], {"chdefine1": "E2ESABCD"})

    def test_integer_column_skips_fraction_and_missing_head(self) -> None:
        client = _client()
        status, note = _run(client, _sql(kinds="i||n|", defines="ROW:3\n"))
        self.assertEqual(status, "PASS", note)
        real = [fields for route, fields in client.calls if route == _GEN][3]
        self.assertEqual(real["lines"][0].get("cbdefine1"), None)
        self.assertEqual(real["lines"][0]["cbdefine3"], 3)
        self.assertNotIn("head", real)

    def test_fail_when_sum_not_kept(self) -> None:
        money = "ROW:2.000000|2.000000|1.000000|1.770000|0.230000\n"
        status, note = _run(_client(), _sql(money=money))
        self.assertEqual(status, "FAIL")
        self.assertIn("价税合计 2.01", note)

    def test_fail_when_head_define_not_stored(self) -> None:
        status, note = _run(_client(), _sql(defines="ROW:1.500000|2|3|\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("chdefine1", note)

    def test_fail_when_settle_not_added(self) -> None:
        status, note = _run(_client(), _sql(after="0.0000"))
        self.assertEqual(status, "FAIL")
        self.assertIn("累计开票", note)


if __name__ == "__main__":
    unittest.main()
