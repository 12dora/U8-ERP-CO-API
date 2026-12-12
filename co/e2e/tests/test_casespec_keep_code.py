"""修改时改单号（keep_code：销售出库单 ccode、发货单 cdlcode）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import keep_code as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.keep_code_sql import (
    head_sql,
    history_sql,
    keep_code_samples,
    line_bars_sql,
    lines_sql,
    other_code_sql,
    out_source_code_sql,
    rule_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_GEN = "/v1/vouchers/generate"
_PICK = "ROW:C900001|01|D01|P900001|A01|01\n"
_OLD = "ROW:DEMO-001||\n"
_NEW = "ROW:DEMO-002||\n"
_KEPT = "ROW:DEMO-001||||st32|DEMO-001\n"
_HISTORY = "ROW:|3110\n"
_LINES = "ROW:51|2.0000|2.00\n"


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
        self.queries: list[str] = []

    def __call__(self, _env: object, query: str, _label: str) -> str:
        self.queries.append(query)
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _out_client(kept: dict | None = None) -> _Replay:
    bad = U8CoError(400, "bad_request", "单号不能含空白、控制字符或「|」")
    taken = U8CoError(409, "code_taken", "销售出库单单号已被别的单据使用：DEMO-009")
    locked = U8CoError(409, "state_mismatch", "单据已审核")
    done = kept or _ok(id=12, code="DEMO-001")
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        _GEN: [_ok(id=9, lines=1), _ok(id=11, ids=[11]), _ok(id=12, ids=[12])],
        _UPDATE: [bad, taken, _ok(dry_run=True), done, done, _ok(id=12, code="DEMO-001"), locked],
        _VERIFY: [_ok() for _ in range(6)],
        _DELETE: [_ok(deleted=True) for _ in range(4)],
    })


def _out_sql(rule: str = "ROW:0|1\n", heads: list[str] | None = None) -> _Sql:
    return _Sql([
        ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
        ("MIN(d.iSOsID)", ["ROW:31\n"]),
        ("MIN(x.iDLsID)", ["ROW:41\n"]),
        ("FROM dbo.VoucherNumber", [rule]),
        ("AS h WHERE h.ID = 11", [_OLD]),
        ("AS h WHERE h.ID <> 12", ["ROW:DEMO-009\n"]),
        ("AS h WHERE h.ID = 12", heads if heads is not None else [_NEW] * 4 + [_KEPT] * 4),
        ("FROM dbo.VoucherHistory", [_HISTORY, _HISTORY]),
        ("CONVERT(decimal(18,2)", [_LINES, _LINES]),
        ("FROM dbo.rdrecords32 AS b", ["ROW:||st32|DEMO-001|1\n"]),
    ])


def _sent(client: _Replay, route: str) -> list[dict]:
    return [fields for one, fields in client.calls if one == route]


def _run(op, client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(m.os, "urandom", return_value=bytes((0xAB, 0xCD))):
        return op(_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops_and_routes(self) -> None:
        specs = m.keep_code_cases()
        self.assertEqual([spec.name for spec in specs], ["keep-code-sale-out", "keep-code-dispatch"])
        for spec in specs:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(spec.requires_login)
            self.assertIn(_UPDATE, spec.routes)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))


class SqlTests(unittest.TestCase):
    def test_samples_pass_the_guard(self) -> None:
        names = {name for name, _sql in sample_sql()}
        for name, query in keep_code_samples():
            self.assertIn(name, names)
            self.assertEqual(sql_block_reason(query), "", name)

    def test_shapes(self) -> None:
        self.assertIn("CardNumber = N'0303'", rule_sql("sale_out"))
        self.assertIn("CardNumber = N'01'", rule_sql("dispatch"))
        self.assertIn("FROM dbo.rdrecord32 AS h WHERE h.ID = 5", head_sql("sale_out", "5"))
        self.assertIn("h.cVerifier", head_sql("dispatch", "5"))
        self.assertIn("ORDER BY b.iDLsID", line_bars_sql("dispatch", "5"))
        self.assertIn("CardNumber = N'01'", history_sql("dispatch"))
        self.assertIn("b.iSum", lines_sql("dispatch", "5"))
        self.assertIn("b.cbdlcode", out_source_code_sql("5"))
        self.assertIn("h.cDLCode NOT LIKE", other_code_sql("dispatch", "5"))
        with self.assertRaises(ValueError):
            head_sql("sale_return", "5")
        with self.assertRaises(ValueError):
            head_sql("sale_out", "5; drop")


class SaleOutReplayTests(unittest.TestCase):
    def test_pass_renames_back_to_the_deleted_code(self) -> None:
        client = _out_client()
        status, note = _run(m.keep_code_sale_out, client, _out_sql())
        self.assertEqual(status, "PASS", note)
        updates = _sent(client, _UPDATE)
        self.assertEqual([one["head"] for one in updates[:2]], [{"ccode": "DEMO|1"}, {"ccode": "DEMO-009"}])
        self.assertTrue(updates[2]["dry_run"])
        self.assertEqual(updates[3]["head"], {"ccode": "DEMO-001"})
        self.assertEqual(updates[3]["idempotency_key"], updates[4]["idempotency_key"])
        deletes = [one["id"] for one in _sent(client, _DELETE)]
        self.assertEqual(deletes, [11, 12, 9, 1])

    def test_auto_numbering_only_checks_the_refusal(self) -> None:
        auto = U8CoError(409, "code_auto_only", "销售出库单的编号规则为完全自动编号，不能指定单号")
        client = _out_client()
        client.answers[_UPDATE] = [auto]
        status, note = _run(m.keep_code_sale_out, client, _out_sql("ROW:0|0\n", [_NEW, _NEW]))
        self.assertEqual(status, "PASS", note)
        self.assertIn("code_auto_only", note)

    def test_wrong_code_in_response_fails(self) -> None:
        client = _out_client(_ok(id=12, code="DEMO-002"))
        status, note = _run(m.keep_code_sale_out, client, _out_sql())
        self.assertEqual(status, "FAIL", note)

    def test_changed_lines_fail(self) -> None:
        client = _out_client()
        sql = _out_sql()
        sql.answers = [(key, ["ROW:51|2.0000|2.00\n", "ROW:51|2.0000|3.00\n"] if key == "CONVERT(decimal(18,2)" else rows)
                       for key, rows in sql.answers]
        status, note = _run(m.keep_code_sale_out, client, sql)
        self.assertEqual(status, "FAIL", note)
        self.assertIn("编号历史或明细行", note)

    def test_stale_barcode_fails(self) -> None:
        stale = "ROW:DEMO-001||||st32|DEMO-002\n"
        client = _out_client()
        status, note = _run(m.keep_code_sale_out, client, _out_sql(heads=[_NEW] * 4 + [_KEPT, _KEPT, stale]))
        self.assertEqual(status, "FAIL", note)
        self.assertIn("原单号", note)


if __name__ == "__main__":
    unittest.main()
