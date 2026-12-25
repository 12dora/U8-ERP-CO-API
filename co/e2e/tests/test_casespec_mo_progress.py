"""进行中的生产订单修改（mo_progress）用例的登记、比例核对和回读 SQL。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import mo_progress as mp
from co.e2e.casespec import ops_run, stock_plus
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Client:
    def __init__(self, answers: list) -> None:
        self.answers = answers
        self.lines: list[dict] = []

    def call(self, _route: str, fields: dict) -> dict:
        self.lines.append(fields["lines"][0])
        answer = self.answers.pop(0)
        if isinstance(answer, Exception):
            raise answer
        return answer


_OK = {"ok": True, "changed": 1}
_BEFORE = "ROW:7|1|5.0000|0\nROW:8|0|2.0000|0\n"
_MORE = "ROW:7|1|5.5000|0\nROW:8|0|2.0000|0\n"


def _run(answers: list, more: str = _MORE, pick: str = "ROW:900|901|10|6\n") -> tuple[tuple[str, str], _Client]:
    client = _Client(answers)
    comps = [_BEFORE, _BEFORE, more, more]

    def sql(_env: object, query: str, _label: str) -> str:
        if "TOP (1)" in query:
            return pick
        if "d.Remark" in query:
            return "ROW:原备注\n"
        if "iNumDecDgt" in query:
            return "ROW:4|2\n"
        return "ROW:1|2|3\n" if "CHECKSUM_AGG" in query else comps.pop(0)

    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-02", bag={})
    with mock.patch.object(stock_plus, "run_guarded", sql):
        return mp.mo_in_progress(env, CaseSpec("s", "s"), Step("custom")), client  # type: ignore[arg-type]


class MoProgressTests(unittest.TestCase):
    def test_registered(self) -> None:
        specs = mp.mo_progress_cases()
        self.assertEqual([spec.name for spec in specs], [mp.NAME, mp.BELOW])
        for spec in specs:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        rows = sample_sql()
        for name, query in mp.mo_progress_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            mp.comps_sql("1; DROP")

    def test_flow(self) -> None:
        refused = U8CoError(409, "u8_rejected", "拒绝", "")
        (status, detail), client = _run([_OK, _OK, refused, _OK])
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([line.get("qty") for line in client.lines], [None, 11.0, 3.0, 10.0])
        self.assertEqual(client.lines[-1]["remark"], "原备注")

    def test_failures(self) -> None:
        (status, detail), _client = _run([_OK, _OK], more=_BEFORE)
        self.assertEqual(status, "FAIL")
        self.assertIn("比例", detail)
        (status, detail), _client = _run([_OK, _OK, _OK])
        self.assertEqual(status, "FAIL")
        self.assertIn("409", detail)
        (status, _detail), client = _run([], pick="\n")
        self.assertEqual((status, client.lines), ("N/A", []))

    def _below(self, answer: object, after: str = "ROW:1\n") -> tuple[tuple[str, str], _Client]:
        client = _Client([answer])
        operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
        env = SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-02", bag={})

        def sql(_env: object, query: str, _label: str) -> str:
            return "ROW:900|901|4\n" if "TOP (1)" in query else (after if client.lines else "ROW:1\n")

        with mock.patch.object(stock_plus, "run_guarded", sql):
            return mp.mo_issued_below(env, CaseSpec("s", "s"), Step("custom")), client  # type: ignore[arg-type]

    def test_below(self) -> None:
        refused = U8CoError(409, "u8_rejected", "拒绝", "")
        (status, detail), client = self._below(refused)
        self.assertEqual((status, client.lines[0]["qty"]), ("PASS", 4.0), detail)
        (status, detail), _client = self._below(refused, after="ROW:2\n")
        self.assertEqual(status, "FAIL")
        self.assertIn("回滚", detail)
        self.assertEqual(self._below(_OK)[0][0], "FAIL")

    def test_scaled(self) -> None:
        self.assertEqual(mp.scaled(["7|1|1.0000|3.00"], ["7|1|1.3333|4.00"], Decimal(4) / 3, (4, 2)), [])
        self.assertEqual(len(mp.scaled(["7|0|1.0000|3.00"], ["7|0|1.3333|4.00"], Decimal(4) / 3, (4, 2))), 1)
        self.assertEqual(len(mp.scaled(["7|1|1.0000|0"], ["9|1|2.0000|0"], Decimal(2), (4, 2))), 1)


if __name__ == "__main__":
    unittest.main()
