"""多行发票按行核销用例（writeoff_line）的登记和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.tags import auto_tags, conflicts
from co.e2e.casespec.writeoff_line import NO_LINE_MODE, WRITEOFF_LINE_OPS, line_run, writeoff_line_cases
from co.e2e.casespec.writeoff_multi import writeoff_multi_cases
from co.e2e.casespec.writeoff_multi_sql import line_mode_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "ar-writeoff-line"
_ROUTE = "/v1/arap/writeoff"
_CANCEL = "/v1/arap/writeoff/cancel"
_OPTIONS = "/v1/reports/options"
_SQL = "co.e2e.casespec.writeoff_line.run_guarded"
_MULTI_SQL = "co.e2e.casespec.writeoff_multi.run_guarded"
_SPEC = CaseSpec(_NAME, "s")
_OK = {"ok": True}
_PICK = "11|12|13|14|15"
_BEFORE = "500.00|30.00|10.00|20.00|0|0"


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
        if isinstance(got, U8CoError):
            raise got
        return got


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-02", bag={})


def _row(cell: str) -> str:
    return "ROW:" + cell + "\n" if cell else ""


def _written(lines: list[tuple[int, float]], digits: str, line_id: int | None = None) -> dict:
    item = {"type": "sale_invoice", "id": 13, "line_id": line_id, "amount": sum(v for _l, v in lines),
            "lines": [{"line_id": line, "amount": value} for line, value in lines]}
    return {"ok": True, "cancel_no": "HXAR" + digits, "items": [item]}


def _run(answers: list, pick_rows: list[str], rows: list[str]) -> tuple[tuple[str, str], _Replay]:
    # 挑单、模式走本模块的 run_guarded；余额回读走 writeoff_multi 的（_Ctx.state）。
    client = _Replay(answers)
    with mock.patch(_SQL, side_effect=[_row(cell) for cell in pick_rows]), \
            mock.patch(_MULTI_SQL, side_effect=[_row(cell) for cell in rows]):
        return line_run(_env(client), _SPEC, None), client  # type: ignore[arg-type]


def _line_mode_answers() -> list:
    return [
        {"ok": True, "sys_id": "AR", "items": [], "writeoff_by_line": True},
        _written([(15, 1.0)], "0000000007", 15),
        _OK,
        _written([(14, 1.0), (15, 1.0)], "0000000008"),
        _OK,
        U8CoError(409, "state_mismatch", "销售发票 SOZP0000000001 行 15 的核销金额超过该行未核销余额 20.00"),
    ]


_LINE_ROWS = [_BEFORE, "499.00|29.00|10.00|19.00|1|0", _BEFORE, "498.00|28.00|9.00|19.00|2|0", _BEFORE, _BEFORE]


class LineCatalogTests(unittest.TestCase):
    def test_case_registered(self) -> None:
        (spec,) = writeoff_line_cases()
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertEqual(spec.routes, (_ROUTE, _CANCEL, _OPTIONS))
        self.assertTrue(spec.requires_login and spec.optional)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertEqual(set(WRITEOFF_LINE_OPS), {"hxl_line_ar"})
        self.assertTrue(conflicts(auto_tags(spec), auto_tags(writeoff_multi_cases()[0])))

    def test_changed_writeoff_files_pick_the_case(self) -> None:
        catalog = list(known_names())
        self.assertIn(_NAME, select_changed(["co/bridge/src/ArapWriteoffMerge.cs"], catalog))

    def test_mode_sql_passes_the_guard(self) -> None:
        query = line_mode_sql()
        self.assertEqual(sql_block_reason(query), "")
        self.assertIn("iGatherVertStyle", query)


class LineRunTests(unittest.TestCase):
    def test_line_mode_cycle_passes(self) -> None:
        (status, detail), client = _run(_line_mode_answers(), [_PICK, "3"], _LINE_ROWS)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([r for r, _s in client.calls], [_OPTIONS, _ROUTE, _CANCEL, _ROUTE, _CANCEL, _ROUTE])
        _opts, later, _c1, both, _c2, over = (sent for _r, sent in client.calls)
        self.assertEqual([(i["line_id"], i["amount"]) for i in later["items"]], [(15, 1.0)])
        self.assertEqual([(i["line_id"], i["amount"]) for i in both["items"]], [(15, 1.0), (14, 1.0)])
        self.assertEqual([(i["line_id"], i["amount"]) for i in over["items"]], [(15, 20.01)])

    def test_line_mode_landing_on_wrong_line_fails_and_cancels(self) -> None:
        rows = [_BEFORE, "499.00|29.00|9.00|20.00|1|0"]
        (status, detail), client = _run(_line_mode_answers()[:2] + [_OK], [_PICK, "3"], rows)
        self.assertEqual(status, "FAIL")
        self.assertIn("只核后一行", detail)
        self.assertEqual((client.calls[-1][0], client.calls[-1][1]["cancel_no"]), (_CANCEL, "HXAR0000000007"))

    def test_options_mismatch_fails(self) -> None:
        answers = [{"ok": True, "writeoff_by_line": False}]
        (status, detail), _client = _run(answers, [_PICK, "3"], [_BEFORE])
        self.assertEqual(status, "FAIL")
        self.assertIn("writeoff_by_line", detail)

    def test_order_mode_cycle_passes(self) -> None:
        answers = [
            U8CoError(403, "no_permission", "没有权限"),
            U8CoError(409, "state_mismatch", NO_LINE_MODE),
            _written([(14, 10.0), (15, 1.0)], "0000000009"),
            _OK,
        ]
        rows = [_BEFORE, _BEFORE, "489.00|19.00|0.00|19.00|2|0", _BEFORE]
        (status, detail), client = _run(answers, [_PICK, "2"], rows)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("无权限", detail)
        _opts, later, prefix, _cancel = (sent for _r, sent in client.calls)
        self.assertEqual([(i["line_id"], i["amount"]) for i in later["items"]], [(15, 1.0)])
        self.assertEqual([(i["line_id"], i["amount"]) for i in prefix["items"]], [(14, 10.0), (15, 1.0)])

    def test_order_mode_accepting_a_later_line_fails_and_cancels(self) -> None:
        answers = [{"ok": True, "writeoff_by_line": False}, _written([(15, 1.0)], "0000000010", 15)]
        (status, detail), client = _run(answers, [_PICK, "2"], [_BEFORE])
        self.assertEqual(status, "FAIL")
        self.assertIn(NO_LINE_MODE, detail)
        self.assertEqual(client.calls[-1][1]["cancel_no"], "HXAR0000000010")

    def test_na_without_data(self) -> None:
        (status, _detail), client = _run([], [""], [])
        self.assertEqual(status, "N/A")
        self.assertEqual(client.calls, [])
