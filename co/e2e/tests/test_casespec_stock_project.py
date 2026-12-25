"""出入库单项目、其他入出库红字用例（stock_project）的登记、SQL 形状与失败判定。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from decimal import Decimal
from pathlib import Path
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_project as sp
from co.e2e.casespec import stock_project_sql as q
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"
_WRITES = Path(__file__).resolve().parents[2] / "bridge" / "res" / "write-operations.json"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Run:
    """按 SQL 片段给回读结果、按顺序给响应的替身。"""

    def __init__(self, cells: dict[str, list[str]], answers: list[tuple[int, dict]] | None = None) -> None:
        self._cells, self._answers = cells, list(answers or [])
        self.env = SimpleNamespace(today="2026-01-15")

    def cells(self, query: str) -> list[str]:
        return next((rows for part, rows in self._cells.items() if part in query), [])

    def pick(self, query: str, count: int) -> list[str] | None:
        rows = self.cells(query)
        parts = rows[0].split("|") if rows else []
        return parts if len(parts) == count else None

    def send(self, _route: str, _body: dict) -> tuple[int, dict]:
        return self._answers.pop(0)


class StockProjectTest(unittest.TestCase):
    def test_registered(self) -> None:
        names = {spec.name for spec in sp.stock_project_cases()}
        self.assertLessEqual(names, set(known_names()))
        self.assertTrue(all(ops_run.has_op(name) for name in sp.STOCK_PROJECT_OPS))
        self.assertEqual({spec.steps[0].sql_name for spec in sp.stock_project_cases()}, set(sp.STOCK_PROJECT_OPS))
        if _SHARDS.is_file():
            shards = json.loads(_SHARDS.read_text(encoding="utf-8"))["lanes"]
            for name in names:
                self.assertEqual(sum(name in cases for cases in shards.values()), 1, name)
        used = {case for op in json.loads(_WRITES.read_text(encoding="utf-8"))["operations"] for case in op["cases"]}
        self.assertLessEqual(names, used)

    def test_sql_is_read_only_and_rejects_bad_input(self) -> None:
        for name, sql in q.stock_project_samples():
            self.assertIn("ROW:", sql, name)
            self.assertFalse(sql_block_reason(sql), name)
        for call in (lambda: q.projects_sql("fitemss00;x"), lambda: q.lines_sql("99", 1), lambda: q.lines_sql("09", 0)):
            with self.assertRaises(ValueError):
                call()

    def test_projects_prefers_two_classes(self) -> None:
        cells = {"FROM dbo.fitem AS f\nWHERE": ["00|fitemss00", "ch|inventory"], "dbo.fitemss00": ["O|A1", "O|A2", "C|A9"],
                 "bPosEnd": ["W01|P1|P2|I0001|I0002"]}
        have = sp._projects(_Run(cells))
        self.assertEqual(have.first, {"citem_class": "00", "citemcode": "A1"})
        self.assertEqual(have.second, {"citem_class": "ch", "citemcode": "I0001"})
        self.assertEqual(have.closed, {"citem_class": "00", "citemcode": "A9"})
        with self.assertRaises(_NotApplicable):
            sp._projects(_Run({}))

    def test_project_readback(self) -> None:
        run = _Run({"rdrecords09": ["11|I0001|-2.00|0.00|-6.00|P1|00|A1|1", "12|I0001|1.00|0.00|0.00||||N"]})
        row = sp._lines(run, "other_out", 5)[0]
        self.assertEqual((row.key, row.qty, row.project), (11, Decimal(-2), "00|A1"))
        sp._want_project(run, ("other_out", 5), {"citem_class": "00", "citemcode": "a1"}, "x")
        sp._want_project(run, ("other_out", 5), sp._NONE, "x", 1)
        with self.assertRaises(_Fail):
            sp._want_project(run, ("other_out", 5), sp._NONE, "x")

    def test_refusal_needs_status_and_field(self) -> None:
        body = {"code": "bad_request", "field": "lines.0.citemcode"}
        sp._refused(_Run({}, [(400, body)]), "/x", {}, "citemcode", "x")
        for answer in ((200, {}), (400, {"field": "lines.0.citem_class"})):
            with self.assertRaises(_Fail):
                sp._refused(_Run({}, [answer]), "/x", {}, "citemcode", "x")


if __name__ == "__main__":
    unittest.main()
