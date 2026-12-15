"""退货单立账字段用例（return_credit）的登记、SQL 形状与回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import return_credit as m
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.return_credit_sql import pick_return_credit_sql, return_credit_samples
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_AFTER_SHIP = "ISNULL(a.dblZQNum, 0) > 0"
_AFTER_BILL = "ISNULL(a.iLZYJ, -1) = 1"
_NONE = "LTRIM(RTRIM(ISNULL(h.cGatheringPlan, N''))) = N''"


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
        raise AssertionError("没有准备回答：" + query[:120])


def _run(client: _Replay, sql: _Sql, today: str = "2026-12-14") -> tuple[str, str]:
    operator = SimpleNamespace(acc="802", year="2026", code="op001", password="pw")
    env = SimpleNamespace(client=client, operator=operator, year="2026", today=today, bag={})
    with mock.patch.object(sp, "run_guarded", sql):
        return m.sale_return_credit(env, _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_tags_and_routes(self) -> None:
        (spec,) = m.return_credit_cases()
        self.assertEqual(spec.name, "sale-return-credit")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertEqual(spec.routes, (_GEN, _DELETE))
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("new:sale_return", spec.tags)

    def test_samples_pass_guard_and_pickers_filter_by_agreement(self) -> None:
        rows = sample_sql()
        for name, query in return_credit_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertIn("a.iLZYJ, -1) = 0", pick_return_credit_sql("after_ship", "2026-12-14"))
        self.assertIn("a.iLZYJ, -1) = 1", pick_return_credit_sql("after_bill", "2026-12-14"))
        self.assertIn("iLZFS", pick_return_credit_sql("after_bill", "2026-12-14"))
        self.assertIn("< CONVERT(date, N'2026-12-14', 23)", pick_return_credit_sql("none", "2026-12-14"))
        with self.assertRaises(ValueError):
            pick_return_credit_sql("none", "2026-12-14' OR 1=1--")
        with self.assertRaises(KeyError):
            pick_return_credit_sql("bogus", "2026-12-14")


class ReplayTests(unittest.TestCase):
    def test_pass_red_dispatch_follows_return_date_and_agreement(self) -> None:
        client = _Replay({_GEN: [{"ok": True, "id": 911}, {"ok": True, "id": 912}], _DELETE: [{"ok": True}, {"ok": True}]})
        sql = _Sql([
            (_AFTER_SHIP, ["ROW:11|111|P01|3|30\n"]),
            # 退货日期是今天 12-14：立账日 = 12-17，到期日 = 立账日 + 30 天
            ("WHERE h.DLID = 911;", ["ROW:1|P01|2026-12-17|30|2027-01-16\n"]),
            (_AFTER_BILL, ["ROW:12|112|P07|3|60\n"]),
            ("WHERE h.DLID = 912;", ["ROW:0|P07|||\n"]),
            (_NONE, [""]),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "PASS", note)
        self.assertIn("c 无协议：跳过", note)
        self.assertEqual([route for route, _ in client.calls], [_GEN, _GEN, _DELETE, _DELETE])
        head = client.calls[0][1]["head"]
        self.assertEqual(head, {"ddate": "2026-12-14", "invoiced": False})

    def test_fail_when_red_dispatch_inherits_source_credit(self) -> None:
        # 旧行为：红字发货单沿用蓝字发货单的立账日（蓝字发货日期起算），不是退货日期起算。
        client = _Replay({_GEN: [{"ok": True, "id": 913}], _DELETE: [{"ok": True}]})
        sql = _Sql([
            (_AFTER_SHIP, ["ROW:13|113|P01|3|30\n"]),
            ("WHERE h.DLID = 913;", ["ROW:1|P01|2026-12-01|30|2026-12-31\n"]),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("立账字段期望", note)
        self.assertEqual([route for route, _ in client.calls], [_GEN, _DELETE])

    def test_missing_required_branch_fails(self) -> None:
        sql = _Sql([(_AFTER_SHIP, [""]), (_AFTER_BILL, [""]), (_NONE, [""])])
        status, note = _run(_Replay({}), sql)
        self.assertEqual(status, "FAIL", note)
        self.assertIn("a 发货后N天", note)
        self.assertIn("b 开票后", note)


if __name__ == "__main__":
    unittest.main()
