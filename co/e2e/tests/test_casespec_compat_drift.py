"""库结构变化的自检用例（compat-drift）：定义的读取与重建、差异判定、还原。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import compat_drift as drift
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.tests import support

_DB = "UFDATA_999_2026"
_SCOPE = "db:" + _DB
_VIEW_TEXT = "\r\ncreate view v as\n\tselect a from t where x = '中'\n"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _row(key: str, change: str, before: object = None, after: object = None) -> dict:
    return {"scope": _SCOPE, "key": key, "change": change, "before": before, "after": after}


def _expected_rows() -> list[dict]:
    base = "dbo." + drift.BASE_VIEW
    return [
        _row(drift.VIEW + "#body", "changed", "1", "2"),
        _row(drift.TOP_VIEW + "#deps", "changed", {base: "1"}, {base: "2"}),
        _row(f"{drift.TABLE}.{drift.COLUMN}", "changed", "a", "b"),
        _row(f"{drift.TABLE}#trigger.{drift.TRIGGER}", "added", None, "x"),
    ]


def _reply(rows: list[dict], summary: str = "ok", **more: object) -> dict:
    return {"ok": True, "summary": summary, "baseline": {"accepted_at": "2026-01-01T00:00:00Z"}, "changes": rows,
            "changes_truncated": False, "databases": [{"key": _DB}, {"key": "UFSystem"}], **more}


def _problem(after: list[dict], before: list[dict] | None = None) -> str:
    return drift.drift_problem(drift.change_rows({"changes": before or []}), drift.change_rows({"changes": after}), drift.expected(_DB))


def _part(text: str) -> str:
    return "11:" + text.encode("utf-16-le").hex().upper()


def _sql_answer(query: str) -> str:
    if "sql_modules" in query:
        return "part\n----\n" + _part(_VIEW_TEXT)
    return "ROW:nvarchar|240|1" if "sys.columns" in query else ""


class TextTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual(list(known_names()).count("compat-drift"), 1)
        self.assertTrue(ops_run.has_op(drift.OP))
        self.assertTrue(drift.compat_drift_cases()[0].exclusive)

    def test_definition_round_trip(self) -> None:
        text = "part\n----\n" + _part(_VIEW_TEXT[:9]) + "\n" + _part(_VIEW_TEXT[9:]) + "\n"
        self.assertEqual(drift.parse_definition(text), ("11", _VIEW_TEXT))
        self.assertEqual(drift.parse_definition("part\n----\n"), ("", ""))

    def test_narrowed_changes_only_the_last_where(self) -> None:
        self.assertEqual(drift.narrowed("a where b (c WHERE d)"), "a where b (c WHERE 1=1 and d)")
        self.assertEqual(drift.narrowed("no condition"), "no condition")

    def test_rebuild_keeps_settings_and_text(self) -> None:
        sql = drift.rebuild_sql("v", "01", _VIEW_TEXT)
        self.assertIn("QUOTED_IDENTIFIER OFF; SET ANSI_NULLS ON", sql)
        self.assertIn("DROP VIEW dbo.v;\nGO\n" + _VIEW_TEXT + "\nGO\nCOMMIT", sql)


class JudgeTests(unittest.TestCase):
    def test_expected_changes_pass(self) -> None:
        also = _row("other#deps", "changed", {"dbo.Caq_CoBase": "1"}, {"dbo.Caq_CoBase": "2"})
        old = _row("t.c", "removed")
        self.assertEqual(_problem([*_expected_rows(), also, old], [old]), "")

    def test_missing_and_extra_changes_fail(self) -> None:
        self.assertIn("没报出", _problem(_expected_rows()[1:]))
        self.assertIn(drift.CLASS_TABLE, _problem([*_expected_rows(), _row(drift.CLASS_TABLE, "added")]))
        foreign = _row("other#deps", "changed", {"dbo.z": "1"}, {"dbo.z": "2"})
        self.assertIn("other#deps", _problem([*_expected_rows(), foreign]))

    def test_dependency_must_name_the_base_view(self) -> None:
        rows = _expected_rows()
        rows[1] = _row(drift.TOP_VIEW + "#deps", "changed", {"dbo." + drift.BASE_VIEW: "1"}, {})
        self.assertIn("#deps", _problem(rows))


class DrillTests(unittest.TestCase):
    def _run(self, replies: list[dict], fail_at: str = "") -> tuple[tuple[str, str], list[str]]:
        sent: list[str] = []

        def sql(_env: object, query: str, _label: str) -> str:
            sent.append(query)
            if fail_at and fail_at in query:
                raise RuntimeError("SQL 失败")
            return _sql_answer(query)

        answers = iter([(200, reply) for reply in replies])
        with (
            mock.patch.object(drift, "run_guarded", sql),
            mock.patch.object(drift, "invoke", lambda *_args: next(answers)),
            mock.patch.object(drift, "auth_fields", lambda _env: {}),
        ):
            spec = drift.compat_drift_cases()[0]
            result = drift.compat_drift(SimpleNamespace(client=None), spec, spec.steps[0])
        return result, sent

    def test_pass_and_restored_in_reverse(self) -> None:
        (status, detail), sent = self._run([_reply([]), _reply(_expected_rows(), "drift"), _reply([])])
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(sent[-5:-2], [drift.CLASS_DROP, drift.TRIGGER_DROP, drift.resize_sql(240)])
        self.assertIn(_VIEW_TEXT, sent[-1])

    def test_failed_change_restores_the_done_ones(self) -> None:
        (status, _detail), sent = self._run([_reply([])], "CREATE TRIGGER")
        self.assertEqual(status, "FAIL")
        self.assertNotIn(drift.TRIGGER_DROP, sent)
        self.assertEqual(sent[-3], drift.resize_sql(240))

    def test_not_restored_fails(self) -> None:
        (status, detail), _sent = self._run([_reply([]), _reply(_expected_rows(), "drift")], drift.CLASS_DROP)
        self.assertEqual((status, detail), ("FAIL", "1 处改动没有还原"))
        (status, _detail), _sent = self._run([_reply([]), _reply(_expected_rows(), "drift"), _reply(_expected_rows()[:1])])
        self.assertEqual(status, "FAIL")

    def test_not_applicable_without_a_comparable_baseline(self) -> None:
        for reply in (_reply([], "no_baseline", baseline=None), _reply([], changes_truncated=True)):
            (status, _detail), sent = self._run([reply])
            self.assertEqual((status, sent), ("N/A", []))


if __name__ == "__main__":
    unittest.main()
