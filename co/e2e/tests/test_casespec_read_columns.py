"""读取补充字段与列表行版本只读核对（read_columns）的登记和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import read_columns as rc
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _replay(ufts: str, line: dict) -> object:
    def call(_env: object, route: str, body: dict) -> tuple[int, dict]:
        if body["type"] != "production_order":
            return 200, {"ok": True, "items": []}
        if route.endswith("/list"):
            return 200, {"ok": True, "items": [{"id": 7, "ufts": ufts}]}
        return 200, {"ok": True, "lines": [line], "allocations": [{"Ufts": "0000000000000020"}]}

    return call


def _run(call: object) -> tuple[str, str]:
    env = SimpleNamespace(client=object(), bag={})
    with mock.patch.object(rc, "send", call):
        return rc.read_columns(env, CaseSpec("s", "s"), Step("custom"))  # type: ignore[arg-type]


_LINE = {"StartDate": "2026-01-16", "DueDate": "2026-01-23", "Ufts": "0000000000000010"}


class ReadColumnsTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertIn("read-columns", known_names())
        self.assertTrue(ops_run.has_op("read_columns"))

    def test_pass(self) -> None:
        self.assertEqual(_run(_replay("32", _LINE))[0], "PASS")

    def test_allocation_newer_than_list_fails(self) -> None:
        verdict, note = _run(_replay("31", _LINE))
        self.assertEqual(verdict, "FAIL")
        self.assertIn("小于", note)

    def test_missing_plan_date_fails(self) -> None:
        verdict, note = _run(_replay("32", {"DueDate": "2026-01-23", "Ufts": "01"}))
        self.assertEqual(verdict, "FAIL")
        self.assertIn("StartDate", note)


if __name__ == "__main__":
    unittest.main()
