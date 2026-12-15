"""发货单立账字段用例（dispatch_credit）的登记、SQL 形状与回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import dispatch_credit as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.dispatch_credit_sql import dispatch_credit_samples, disp_credit_sql, pick_so_credit_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"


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


def _run(client: _Replay, sql: _Sql, today: str = "2026-12-14", only: str = "") -> tuple[str, str]:
    operator = SimpleNamespace(acc="802", year="2026", code="op001", password="pw")
    env = SimpleNamespace(client=client, operator=operator, year="2026", today=today, bag={})
    branches = m._BRANCHES
    if only:
        # 只跑名字以 only 开头的分支（其余分支的挑单直接记跳过），用来单测某一分支。
        m._BRANCHES = tuple(item for item in branches if item[1].startswith(only))
    try:
        with mock.patch.object(sp, "run_guarded", sql):
            return m.sale_dispatch_credit(env, _SPEC, _STEP)
    finally:
        m._BRANCHES = branches


_AFTER_SHIP = "ISNULL(a.dblZQNum, 0) > 0"
_AFTER_BILL = "ISNULL(a.iLZYJ, -1) = 1"
_PREPAID = "ISNULL(a.iPLNum, 0) = 0 AND ISNULL(a.dblZQNum, 0) = 0"
_NONE = "LTRIM(RTRIM(ISNULL(m.cGatheringPlan, N''))) = N''"


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_tags_and_routes(self) -> None:
        (spec,) = m.dispatch_credit_cases()
        self.assertEqual(spec.name, "sale-dispatch-credit")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertEqual(spec.routes, (_GEN, _UPDATE, _DELETE))
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_samples_pass_guard_and_pickers_filter_by_agreement(self) -> None:
        rows = sample_sql()
        for name, query in dispatch_credit_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertIn("a.iLZYJ, -1) = 0", pick_so_credit_sql("after_ship"))
        self.assertIn("a.iLZYJ, -1) = 1", pick_so_credit_sql("after_bill"))
        self.assertIn("iLZFS", pick_so_credit_sql("after_bill"))
        for kind in ("prepaid", "after_ship", "after_bill", "none"):
            self.assertNotIn("N'|' + N'|'", pick_so_credit_sql(kind))
        with self.assertRaises(ValueError):
            disp_credit_sql("0")
        with self.assertRaises(KeyError):
            pick_so_credit_sql("bogus")


class ReplayTests(unittest.TestCase):
    def test_pass_with_optional_branches_skipped(self) -> None:
        client = _Replay({
            _GEN: [{"ok": True, "id": 901}, {"ok": True, "id": 902}],
            _UPDATE: [{"ok": True}, {"ok": True}],
            _DELETE: [{"ok": True}, {"ok": True}],
        })
        sql = _Sql([
            (_PREPAID, [""]),
            (_AFTER_SHIP, ["ROW:11|111|WH|P01|3|60\n"]),
            # 发货日期先落在 12-11（本月内今天之前），再改到今天 12-14：立账日、到期日跟着往后
            ("WHERE h.DLID = 901;", ["ROW:1|P01|2026-12-14|60|2027-02-12\n", "ROW:1|P01|2026-12-17|60|2027-02-15\n"]),
            (_AFTER_BILL, ["ROW:12|112|WH|P07|3|60\n"]),
            ("WHERE h.DLID = 902;", ["ROW:0|P07|||\n", "ROW:0|P07|||\n"]),
            (_NONE, [""]),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "PASS", note)
        self.assertIn("2026-12-11 改到 2026-12-14 后到期日 2027-02-15", note)
        routes = [route for route, _ in client.calls]
        self.assertEqual(routes, [_GEN, _UPDATE, _GEN, _UPDATE, _DELETE, _DELETE])
        self.assertEqual(client.calls[0][1]["head"]["dDate"], "2026-12-11")
        self.assertEqual(client.calls[1][1]["head"], {"ddate": "2026-12-14"})

    def test_fail_when_due_date_not_recomputed_after_date_edit(self) -> None:
        # 改发货日期后立账字段还停在旧日期（桥没重算）：必须 FAIL，发货单照常清理。
        client = _Replay({_GEN: [{"ok": True, "id": 904}], _UPDATE: [{"ok": True}], _DELETE: [{"ok": True}]})
        sql = _Sql([
            (_PREPAID, ["ROW:14|114|WH|P09|0|0\n"]),
            ("WHERE h.DLID = 904;", ["ROW:1|P09|2026-12-11|0|2026-12-11\n", "ROW:1|P09|2026-12-11|0|2026-12-11\n"]),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("改发货日期后的发货单", note)
        self.assertEqual([route for route, _ in client.calls], [_GEN, _UPDATE, _DELETE])

    def test_no_date_edit_on_first_day_of_month(self) -> None:
        # 月初「今天之前」会跨月：发货日期就是今天，不改日期，说明里写明。
        client = _Replay({_GEN: [{"ok": True, "id": 905}], _DELETE: [{"ok": True}]})
        sql = _Sql([(_PREPAID, ["ROW:15|115|WH|P09|0|0\n"]), ("WHERE h.DLID = 905;", ["ROW:1|P09|2026-12-01|0|2026-12-01\n"])])
        status, note = _run(client, sql, today="2026-12-01", only="a1")
        self.assertEqual(status, "PASS", note)
        self.assertIn("未测改日期", note)
        self.assertEqual([route for route, _ in client.calls], [_GEN, _DELETE])

    def test_missing_required_branch_fails(self) -> None:
        sql = _Sql([(_PREPAID, [""]), (_AFTER_SHIP, [""]), (_AFTER_BILL, [""]), (_NONE, [""])])
        status, note = _run(_Replay({}), sql)
        self.assertEqual(status, "FAIL", note)
        self.assertIn("a2 发货后N天", note)
        self.assertIn("b 开票后", note)

    def test_fail_when_dispatch_has_no_credit_dates_and_still_deletes(self) -> None:
        # 旧行为：协议 iLZYJ=0 的订单生出的发货单 bCredit=0、没有到期日。
        client = _Replay({_GEN: [{"ok": True, "id": 903}], _DELETE: [{"ok": True}]})
        sql = _Sql([
            (_PREPAID, [""]),
            (_AFTER_SHIP, ["ROW:13|113|WH|P01|3|60\n"]),
            ("WHERE h.DLID = 903;", ["ROW:0|P01|||\n"]),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("立账字段期望", note)
        self.assertEqual([route for route, _ in client.calls], [_GEN, _DELETE])


if __name__ == "__main__":
    unittest.main()
