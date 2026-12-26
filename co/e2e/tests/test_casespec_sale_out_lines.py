"""销售出库按行生单（sale_out_lines）的登记、SQL 形状、逐列比对和流程回放。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import flip_util as fu
from co.e2e.casespec import ops_run
from co.e2e.casespec import sale_out_lines as m
from co.e2e.casespec import sale_out_lines_sql as q
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.test_casespec_sale_out_trim import _env, _GEN, _ok, _Replay, _rows, _SPEC, _Sql, _STEP

_EXCLUSIVE = {"sale-out-lines-warehouse", "sale-out-lines-short-other", "sale-out-over-dispatch"}
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _refuse(status: int, code: str, message: str, **more: object) -> U8CoError:
    return U8CoError(status, code, message, **more)


def _run(op, client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(fu, "run_guarded", sql):
        return op(_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_exclusive_and_sharded(self) -> None:
        names = known_names()
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        placed = shards["lanes"]["prod1"] + shards["lanes"]["prod4"]
        for spec in m.sale_out_lines_cases():
            with self.subTest(case=spec.name):
                self.assertEqual(names.count(spec.name), 1)
                self.assertEqual(spec.exclusive, spec.name in _EXCLUSIVE)
                self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
                self.assertIn("stock", auto_tags(spec))
                self.assertEqual(placed.count(spec.name), 1)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in q.sale_out_lines_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)

    def test_values_are_checked_before_they_reach_sql(self) -> None:
        self.assertIn("fOutExcess = NULL", q.excess_set_sql("I1", ""))
        for call in (
            lambda: q.excess_set_sql("I1", "1;"), lambda: q.excess_set_sql("I'1", "1"),
            lambda: q.option_sql("bOther"), lambda: q.qa_flag_sql("7", "x", True), lambda: q.stock_state_sql("W'", "I1"),
        ):
            with self.assertRaises(ValueError):
                call()


def _doc(line: int, **more: object) -> dict:
    return {"type": "sale_out", "head": {"id": line, "cwhcode": "W1"}, "lines": [{"autoid": line, "idlsid": 21, **more}]}


class FreezeSqlTests(unittest.TestCase):
    def test_flag_and_code_are_checked(self) -> None:
        self.assertIn("bFreeze = 1 WHERE cWhCode = N'W01'", q.freeze_sql("W01", "1"))
        self.assertIn("bFreeze = 0", q.freeze_sql("W01", "0"))
        self.assertIn("bFreeze = NULL", q.freeze_sql("W01", ""))
        for call in (lambda: q.freeze_sql("W01'--", "1"), lambda: q.freeze_sql("W01", "1; DROP")):
            with self.assertRaises(ValueError):
                call()


class RefusedCallTests(unittest.TestCase):
    def test_document_made_by_a_non_200_answer_is_registered(self) -> None:
        client = _Replay({_GEN: [_refuse(504, "outcome_unknown", "超时")]})
        with mock.patch.object(sp, "run_guarded", _Sql([("SELECT DISTINCT b.ID", [_rows("5")])])):
            run = sp._Run(_env(client), _SPEC)
            self.assertEqual(m._gen(run, 7, None)[0], 504)
        self.assertEqual([(extra["type"], extra["id"]) for _route, extra, _what in run.undo], [("sale_out", 5)])


class FlagTests(unittest.TestCase):
    def _freeze(self, first: str) -> list[str]:
        sql = _Sql([("bFreeze = 1", [first]), ("ISNULL(CONVERT", [_rows("1|")]), ("bFreeze = NULL", [_rows("1")])])
        with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(m, "_refused", lambda *_a, **_k: {}):
            run = sp._Run(_env(_Replay({})), _SPEC)
            if first == _rows("1"):
                m._wh_frozen(run, 7, 21, "W2")
            else:
                with self.assertRaises(sp._Fail):
                    m._wh_frozen(run, 7, 21, "W2")
        return sql.seen

    def test_null_is_written_back(self) -> None:
        self.assertIn("bFreeze = NULL", self._freeze(_rows("1"))[-1])

    def test_failed_first_write_is_still_restored(self) -> None:
        self.assertIn("bFreeze = NULL", self._freeze("")[-1])


class DiffTests(unittest.TestCase):
    def test_only_keys_and_numbers_may_differ(self) -> None:
        self.assertEqual(m.doc_diff([_doc(1, iquantity=2, cchecksignflag="A")], [_doc(9, iquantity=2, cchecksignflag="B")]), [])

    def test_reports_other_columns_and_missing_rows(self) -> None:
        self.assertEqual(m.doc_diff([_doc(1, inum=None)], [_doc(9, inum=2)]), ["inum：整单 2，按行 None"])
        self.assertTrue(m.doc_diff([], [_doc(9)]))


_LINE = "21|11|W1|1.0000|{0}.0000"


def _qa_sql(after_refused: str = "") -> _Sql:
    return _Sql([
        ("ORDER BY ISNULL(i.iGroupType", [_rows("C1|ST|D1|P1|I1|W1")]),
        ("SO_SODetails AS d WHERE d.ID", [_rows("11")]),
        ("DispatchLists AS x WHERE x.DLID", [_rows(_LINE.format(0))]),
        ("bQANeedCheck = 1", [_rows("1")]),
        ("bQANeedCheck = 0", [_rows("1")]),
        ("SELECT DISTINCT b.ID", [after_refused, _rows("5")]),
    ])


def _qa_client(first: object) -> _Replay:
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        "/v1/vouchers/verify": [_ok() for _ in range(4)],
        _GEN: [_ok(id=2), first, _ok(id=5)],
        "/v1/vouchers/delete": [_ok(deleted=True) for _ in range(3)],
    })


class QaTests(unittest.TestCase):
    def test_refused_then_made_after_the_flag_is_cleared(self) -> None:
        client, sql = _qa_client(_refuse(409, "state_mismatch", "该行需要发货检验，请在 U8 客户端参照生成")), _qa_sql()
        status, detail = _run(m.sale_out_lines_qa, client, sql)
        self.assertEqual(status, "PASS", detail)
        kinds = [fields["type"] for route, fields in client.calls if route.endswith("/delete")]
        self.assertEqual(kinds, ["sale_out", "dispatch", "sale_order"])

    def test_accepting_the_line_fails_and_still_clears_the_flag(self) -> None:
        client, sql = _qa_client(_ok(id=5)), _qa_sql(_rows("5"))
        status, detail = _run(m.sale_out_lines_qa, client, sql)
        self.assertEqual(status, "FAIL", detail)
        self.assertIn("sale_out", [fields["type"] for route, fields in client.calls if route.endswith("/delete")])
        self.assertTrue(any("bQANeedCheck = 0" in query for query in sql.seen))


class StatusTests(unittest.TestCase):
    def _run_with(self, code: str) -> tuple[str, str]:
        client = _Replay({
            "/v1/vouchers/create": [_ok(id=1)],
            "/v1/vouchers/verify": [_ok() for _ in range(4)],
            _GEN: [_ok(id=2), _ok(id=5, ids=[5, 6])],
            "/v1/idempotency/status": [_ok(state="executed", doc_id="5", doc_code=code)],
            "/v1/vouchers/delete": [_ok(deleted=True) for _ in range(4)],
        })
        sql = _Sql([
            ("CROSS APPLY", [_rows("C1|ST|D1|P1|I1|W1|W2")]),
            ("SO_SODetails AS d WHERE d.ID", [_rows("11", "12")]),
            ("DispatchLists AS x WHERE x.DLID", [_rows("21|11|W1|1.0000|0.0000", "22|12|W2|1.0000|0.0000")]),
            ("SELECT DISTINCT b.ID", [_rows("5", "6")]),
            ("LTRIM(RTRIM(r.cCode))", [_rows("DEMO-001")]),
        ])
        return _run(m.sale_out_lines_status, client, sql)

    def test_first_document_with_its_own_code(self) -> None:
        status, detail = self._run_with("DEMO-001")
        self.assertEqual(status, "PASS", detail)

    def test_code_of_the_other_document_fails(self) -> None:
        status, detail = self._run_with("DEMO-002")
        self.assertEqual(status, "FAIL", detail)
        self.assertIn("DEMO-002", detail)


class OptionTests(unittest.TestCase):
    def test_missing_option_is_not_applicable(self) -> None:
        status, _detail = _run(m.sale_out_lines_warehouse, _Replay({}), _Sql([("AccInformation", [""])]))
        self.assertEqual(status, "N/A")

    def test_option_is_restored_to_the_old_value(self) -> None:
        sql = _Sql([("SELECT N'ROW:' + N'1|'", [_rows("1|False")]), ("CROSS APPLY", [""]), ("cValue = N'False'", [_rows("1")])])
        status, detail = _run(m.sale_out_over_dispatch, _Replay({}), sql)
        self.assertEqual(status, "N/A", detail)
        self.assertIn("cName = N'bOverDispOut'", sql.seen[-1])


if __name__ == "__main__":
    unittest.main()
