"""销售报价单写入循环（sale_quote_cycle）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import sale_quote_cycle as m
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_quote_cycle_sql import order_link_sql, quote_lines_sql, sale_quote_cycle_samples
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "sale-quote-cycle"
_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_LINES = "FROM dbo.SA_QuoDetails AS d WHERE d.ID"
_LINK = "FROM dbo.SO_SODetails AS s"
_MASTER = "C900001|01|D901|P01|I0001||113|13|"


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
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={"sale_master": _MASTER})


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.sale_quote_cycle(_env(client), _SPEC, _STEP)


def _refused(status: int) -> U8CoError:
    return U8CoError(status, "state_mismatch", "拒绝")


def _client(unverify: object) -> _Replay:
    return _Replay({
        "/v1/vouchers/create": [{"ok": True, "id": 21}],
        "/v1/vouchers/load": [{"ok": True, "code": "0000000021", "lines": [{}, {}]}, U8CoError(404, "not_found", "单据不存在")],
        "/v1/vouchers/update": [{"ok": True}, _refused(409)],
        "/v1/vouchers/verify": [{"ok": True}, unverify, {"ok": True}],
        "/v1/vouchers/generate": [{"ok": True, "id": 31}, _refused(409)],
        "/v1/vouchers/delete": [_refused(409), {"ok": True, "deleted": True}, {"ok": True, "deleted": True}],
    })


def _sql(after_delete: str = "0.0000") -> _Sql:
    lines = [
        "ROW:11|4.0000|0.0000|452.0000\nROW:12|4.0000|0.0000|452.0000\n",
        "ROW:11|3.0000|0.0000|339.0000\nROW:13|2.0000|0.0000|226.0000\n",
        "ROW:11|3.0000|2.0000|339.0000\nROW:13|2.0000|0.0000|226.0000\n",
        f"ROW:11|3.0000|{after_delete}|339.0000\nROW:13|2.0000|0.0000|226.0000\n",
    ]
    return _Sql([(_LINES, lines), (_LINK, ["ROW:11|2.0000\n"])])


def _order(client: _Replay) -> list[tuple[str, str, str]]:
    return [(route.rsplit("/", 1)[1], fields["type"], fields.get("action", "")) for route, fields in client.calls]


class RegistryTests(unittest.TestCase):
    def test_registered_with_op_and_tags(self) -> None:
        cases = m.sale_quote_cases()
        self.assertEqual([spec.name for spec in cases], [_NAME])
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertTrue(ops_run.has_op(cases[0].steps[0].sql_name))
        tags = auto_tags(cases[0])
        for tag in ("new:sale_quote", "w:sale_quote", "new:sale_order"):
            self.assertIn(tag, tags)

    def test_changed_bridge_files_select_the_case(self) -> None:
        for path in ("co/bridge/src/SaleQuoteCo.cs", "co/bridge/src/SaleGenQuote.cs"):
            self.assertIn(_NAME, select_changed([path], [_NAME, "sale-verify"]), path)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in sale_quote_cycle_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("WHERE s.ID = 7 AND m.ID = 8", order_link_sql("7", "8"))
        for call in (lambda: quote_lines_sql("0"), lambda: order_link_sql("7 OR 1=1", "8")):
            with self.assertRaises(ValueError):
                call()


class CycleTests(unittest.TestCase):
    def test_pass_and_cleanup_order(self) -> None:
        client = _client(_refused(409))
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(_order(client), [
            ("create", "sale_quote", ""), ("load", "sale_quote", ""), ("update", "sale_quote", ""),
            ("verify", "sale_quote", "verify"), ("delete", "sale_quote", ""), ("update", "sale_quote", ""),
            ("generate", "sale_order", ""), ("generate", "sale_order", ""), ("verify", "sale_quote", "unverify"),
            ("delete", "sale_order", ""), ("verify", "sale_quote", "unverify"), ("delete", "sale_quote", ""),
            ("load", "sale_quote", ""),
        ])
        edit = client.calls[2][1]
        self.assertEqual([row["op"] for row in edit["lines"]], ["update", "delete", "add"])
        self.assertEqual((edit["lines"][0]["line_id"], edit["lines"][1]["line_id"]), (11, 12))
        generate = client.calls[6][1]
        self.assertEqual((generate["id"], generate["source_type"]), (21, "sale_quote"))
        self.assertEqual(generate["lines"], [{"source_line_id": 11, "quantity": 2}])

    def test_unverify_with_order_must_409(self) -> None:
        status, detail = _run(_client({"ok": True}), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("409", detail)

    def test_ordered_quantity_not_rolled_back_fails(self) -> None:
        status, detail = _run(_client(_refused(409)), _sql(after_delete="2.0000"))
        self.assertEqual(status, "FAIL")
        self.assertIn("累计订货数量", detail)


if __name__ == "__main__":
    unittest.main()
