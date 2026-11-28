"""取消货位用例（stock_pos_clear）的登记、标签、路由、SQL 形状与已结账月份用例的回放核对。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec import stock_pos_clear as spc
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.stock_pos_clear_sql import (
    closed_pick_sql,
    filled_sql,
    head_sql,
    ledger_sql,
    line_ids_sql,
    stock_pos_clear_samples,
)
from co.e2e.casespec.tags import auto_tags, conflicts
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = (
    "stock-position-clear",
    "stock-position-clear-line",
    "stock-position-clear-negative-409",
    "stock-position-clear-closed-409",
)
_CLEAR = "/v1/vouchers/position_clear"
_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Client:
    def __init__(self, answers: list) -> None:
        self.answers = list(answers)
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers.pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-02", bag={})


def _run_closed(client: _Client, replies: list[str]) -> tuple[str, str]:
    answers = iter(replies)
    with mock.patch.object(sp, "run_guarded", side_effect=lambda *_a: next(answers)):
        return spc.pos_clear_closed(_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops_tags_and_routes(self) -> None:
        names = known_names()
        self.assertEqual(tuple(spec.name for spec in spc.stock_pos_clear_cases()), _NAMES)
        for spec in spc.stock_pos_clear_cases():
            self.assertEqual(names.count(spec.name), 1, spec.name)
            self.assertTrue(spec.requires_login)
            self.assertIn(_CLEAR, spec.routes, spec.name)
            self.assertEqual(len(spec.steps), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name), spec.name)
            self.assertIn("stock", auto_tags(spec), spec.name)

    def test_cases_conflict_through_stock_tag(self) -> None:
        cases = {spec.name: spec for spec in spc.stock_pos_clear_cases()}
        whole = auto_tags(cases["stock-position-clear"])
        for name in _NAMES[1:]:
            self.assertTrue(conflicts(auto_tags(cases[name]), whole), name)
        self.assertIn("new:other_out", cases["stock-position-clear"].tags)
        self.assertIn("new:other_in", cases["stock-position-clear-line"].tags)
        self.assertIn("w:other_out", cases["stock-position-clear-negative-409"].tags)
        self.assertIn("w:other_in", cases["stock-position-clear-negative-409"].tags)
        self.assertEqual(cases["stock-position-clear-closed-409"].routes, (_CLEAR,))

    def test_ops_map_covers_every_step(self) -> None:
        wanted = {spec.steps[0].sql_name for spec in spc.stock_pos_clear_cases()}
        self.assertEqual(wanted, set(spc.STOCK_POS_CLEAR_OPS))

    def test_all_on_seed_lane(self) -> None:
        # 私有分片表；公开树里没有。
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        for name in _NAMES:
            self.assertIn(name, shards["lanes"]["seed"])
            self.assertEqual(sum(name in lane for lane in shards["lanes"].values()), 1, name)


class SqlTests(unittest.TestCase):
    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in stock_pos_clear_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)

    def test_shapes(self) -> None:
        self.assertIn("p.cvouchtype = N'08'", ledger_sql("08", "7"))
        self.assertIn("p.RdID = 7", ledger_sql("08", "7"))
        self.assertIn("dbo.rdrecords09 AS b WHERE b.ID = 7", filled_sql("09", "7"))
        self.assertIn("dbo.RdRecord01 AS h WHERE h.ID = 7", head_sql("01", "7"))
        self.assertIn("MIN(b.AutoID)", line_ids_sql("08", "7"))
        self.assertIn("bflag_ST", closed_pick_sql())
        self.assertIn("bWhPos = 1", closed_pick_sql())

    def test_bad_arguments_are_refused(self) -> None:
        for bad in (lambda: ledger_sql("32", "1"), lambda: filled_sql("x", "1"), lambda: head_sql("09", "0"),
                    lambda: line_ids_sql("08", "1; DROP")):
            with self.assertRaises(ValueError):
                bad()


class ClosedPeriodTests(unittest.TestCase):
    def test_refused_with_period_closed_and_ledger_unchanged(self) -> None:
        client = _Client([U8CoError(409, "period_closed", "库存已结账的月份不能取消货位")])
        status, detail = _run_closed(client, ["ROW:other_out|7\n", "ROW:2\n", "ROW:2\n", "ROW:2\n", "ROW:2\n"])
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(client.calls[0][0], _CLEAR)
        self.assertEqual((client.calls[0][1]["type"], client.calls[0][1]["id"]), ("other_out", 7))
        self.assertEqual(len(client.calls), 1)

    def test_wrong_code_fails(self) -> None:
        client = _Client([U8CoError(409, "state_mismatch", "单据没有指定货位")])
        status, detail = _run_closed(client, ["ROW:purchase_in|7\n", "ROW:1\n", "ROW:1\n"])
        self.assertEqual(status, "FAIL")
        self.assertIn("period_closed", detail)

    def test_ledger_changed_fails(self) -> None:
        client = _Client([U8CoError(409, "period_closed", "库存已结账的月份不能取消货位")])
        status, detail = _run_closed(client, ["ROW:other_out|7\n", "ROW:2\n", "ROW:2\n", "ROW:0\n", "ROW:0\n"])
        self.assertEqual(status, "FAIL")
        self.assertIn("台账", detail)

    def test_nothing_to_pick_is_na_without_calls(self) -> None:
        client = _Client([])
        status, _detail = _run_closed(client, [""])
        self.assertEqual(status, "N/A")
        self.assertEqual(client.calls, [])


if __name__ == "__main__":
    unittest.main()
