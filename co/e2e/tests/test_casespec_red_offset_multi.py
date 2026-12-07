"""多行蓝字发票红票对冲用例（red_offset_multi）的登记、SQL 和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.red_offset_multi import RED_MULTI_OPS, red_multi_cases, red_multi_run
from co.e2e.casespec.red_offset_multi_sql import red_multi_pick_sql, red_multi_samples, red_multi_state_sql
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "ar-red-offset-multi"
_ROUTE = "/v1/arap/red_offset"
_CANCEL = "/v1/arap/process/cancel"
_SQL = "co.e2e.casespec.red_offset_multi.run_guarded"
_SPEC = CaseSpec(_NAME, "s")
_BEFORE = "30.00|10.00|20.00|-50.00|0|0|50.00"
# 挑单、执行前、预演整张后、预演第二行后、执行后、取消后。
_ROWS = ["C900001|26|SOZP0000000001|14|15|R0|YS0000000001", _BEFORE, _BEFORE, _BEFORE, "19.00|0.00|19.00|-39.00|2|0|39.00", _BEFORE]


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: list) -> None:
        self.answers = list(answers)
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers.pop(0) if self.answers else {"ok": True}
        if isinstance(got, BaseException):
            raise got
        return got


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-02", bag={})


def _row(cell: str) -> str:
    return "ROW:" + cell + "\n" if cell else ""


def _dry(rows: list[tuple[int, float]]) -> dict:
    blue = [{"type": "26", "id": "SOZP0000000001", "line_id": line, "amount": amount} for line, amount in rows]
    return {"ok": True, "dry_run": True, "mode": "rollback", "detail": {"red_offset": {"blue_rows": blue}}}


def _answers() -> list:
    return [_dry([(14, 10), (15, 1)]), _dry([(14, 1)]), {"ok": True, "cancel_no": "HRAR0000000007"}, {"ok": True}]


def _run(answers: list, rows: list[str]) -> tuple[tuple[str, str], _Replay]:
    client = _Replay(answers)
    with mock.patch(_SQL, side_effect=[_row(cell) for cell in rows]):
        return red_multi_run(_env(client), _SPEC, None), client  # type: ignore[arg-type]


class RedMultiCatalogTests(unittest.TestCase):
    def test_case_registered(self) -> None:
        (spec,) = red_multi_cases()
        self.assertEqual(spec.name, _NAME)
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertEqual(spec.routes, (_ROUTE, _CANCEL))
        self.assertTrue(spec.requires_login and spec.optional)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertEqual(set(RED_MULTI_OPS), {"red_multi_ar"})

    def test_changed_red_files_pick_the_case(self) -> None:
        catalog = list(known_names())
        self.assertIn(_NAME, select_changed(["co/bridge/src/ArapRedPlan.cs"], catalog))


class RedMultiSqlTests(unittest.TestCase):
    def test_reads_pass_the_guard_and_are_in_samples(self) -> None:
        rows = sample_sql()
        for name, query in red_multi_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("b.n = 2 AND b.mn >= 2 AND b.l1 > 0", red_multi_pick_sql())

    def test_rejects_bad_input(self) -> None:
        good = ("C900001", ("26", "SI1"), (1, 2), ("R0", "YS1"))
        bads = (
            ("C9'1", good[1], good[2], good[3]),
            (good[0], ("48", "SI1"), good[2], good[3]),
            (good[0], ("26", "SI'1"), good[2], good[3]),
            (good[0], good[1], (0, 2), good[3]),
            (good[0], good[1], (1, 2), ("R0", "")),
        )
        for bad in bads:
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                red_multi_state_sql(*bad)  # type: ignore[arg-type]


class RedMultiRunTests(unittest.TestCase):
    def test_full_cycle_passes(self) -> None:
        (status, detail), client = _run(_answers(), _ROWS)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([route for route, _sent in client.calls], [_ROUTE, _ROUTE, _ROUTE, _CANCEL])
        whole, second, real, cancel = (sent for _route, sent in client.calls)
        self.assertEqual(whole["blue"], [{"type": "26", "id": "SOZP0000000001", "amount": 11.0}])
        self.assertEqual(whole["red"], [{"type": "R0", "id": "YS0000000001", "amount": 11.0}])
        self.assertTrue(whole["dry_run"])
        self.assertEqual(second["blue"][0]["line_id"], 15)
        self.assertNotIn("dry_run", real)
        self.assertEqual(cancel, {**cancel, "flag": "AR", "cancel_no": "HRAR0000000007"})

    def test_na_without_data(self) -> None:
        (status, _detail), client = _run([], [""])
        self.assertEqual(status, "N/A")
        self.assertEqual(client.calls, [])

    def test_old_bridge_refusal_fails(self) -> None:
        refused = U8CoError(409, "u8_rejected", "红票对冲后核对不符，已回滚")
        (status, detail), client = _run([refused], _ROWS[:2])
        self.assertEqual(status, "FAIL")
        self.assertIn("预演整张", detail)
        self.assertEqual(len(client.calls), 1)

    def test_head_not_restored_after_cancel_fails(self) -> None:
        # 取消处理后红字应收单表头余额没回到原值（旧桥的 BillRedSql 方向反了）。
        rows = _ROWS[:5] + ["30.00|10.00|20.00|-50.00|0|0|28.00"]
        (status, detail), _client = _run(_answers(), rows)
        self.assertEqual(status, "FAIL")
        self.assertIn("取消后", detail)

    def test_wrong_rows_after_real_are_cancelled(self) -> None:
        rows = _ROWS[:4] + ["19.00|1.00|18.00|-39.00|2|0|39.00"]
        (status, detail), client = _run(_answers(), rows)
        self.assertEqual(status, "FAIL")
        self.assertIn("已补偿取消 HRAR0000000007", detail)
        self.assertEqual(client.calls[-1][0], _CANCEL)


class FirstOpenPickTests(unittest.TestCase):
    """arap-red-offset-cycle 只挑蓝字发票第一行有余额的行；ar-writeoff-auto 只挑只有一行余额不为 0 的发票。"""

    def test_red_offset_cycle_picks_the_first_open_blue_line(self) -> None:
        from decimal import Decimal

        from co.e2e.casespec.arap_proc_more_sql import blue_pick_sql, red_src_sql

        for query in (blue_pick_sql("C900001", Decimal("10"), "2026-10-02"), red_src_sql("2026-10-02")):
            self.assertIn("AND e.iBVid < d.iBVid", query)
            self.assertEqual(sql_block_reason(query), "")

    def test_auto_pick_only_takes_single_open_line_invoices(self) -> None:
        from co.e2e.casespec.writeoff_auto_sql import hxa_ar_sql

        query = hxa_ar_sql()
        self.assertIn("ISNULL(d.iBVid, 0) <> o.line", query)
        self.assertEqual(sql_block_reason(query), "")
