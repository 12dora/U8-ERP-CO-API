"""销售出库单修改表头扩展自定义项再审核、弃审（sale_out_hdefine_update）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import sale_out_hdefine_update as m
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_hdefine_update_sql import (
    out_absent_sql,
    out_cols_sql,
    out_gone_sql,
    out_head_sql,
    outs_by_line_sql,
    sale_out_hdefine_samples,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_PICK = "ROW:C900001|01|D01|P900001|A01|01\n"
_TODAY = "2026-10-03"
_COLS = "ROW:chdefine5|float|0|0\nROW:chdefine6|float|0|0\nROW:chdefine7|float|0|0\nROW:chdefine8|float|0|0\n"
_VALUES = {"chdefine5": "1234.5", "chdefine6": "10", "chdefine7": "2468.5", "chdefine8": "1220"}
_EMPTY = "ROW:||||\n"
_FILLED = "ROW:|1234.5|10|2468.5|1220\n"
_VERIFIED = "ROW:张三|1234.5|10|2468.5|1220\n"
_HEADS = [_EMPTY, _EMPTY, _EMPTY, _FILLED, _FILLED, _FILLED, _FILLED, _VERIFIED, _FILLED]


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
        got = self.answers[route].pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]
        self.queries: list[str] = []

    def __call__(self, _env: object, query: str, _label: str) -> str:
        self.queries.append(query)
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today=_TODAY, bag={})


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _dry_head() -> dict:
    # 浮点列经桥规整（去尾零）；组件 DOM 的键名大小写不定。
    return {"cCode": "0000000001", "chDefine5": "1234.5", "chdefine6": "10", "chdefine7": 2468.5, "chdefine8": "1220"}


def _client(blank: object = None, made: object = None, verified: object = None, audited: object = None) -> _Replay:
    missing = U8CoError(400, "bad_request", "账套没有扩展自定义项 chdefine99（表 rdrecord32_extradefine）")
    empty = U8CoError(400, "bad_request", "没有要修改的内容")
    locked = U8CoError(409, "state_mismatch", "单据已审核")
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        "/v1/vouchers/generate": [_ok(id=9, lines=1), made or _ok(id=11, ids=[11])],
        _UPDATE: [missing, _ok(dry_run=True, docs=[{"type": "sale_out", "id": 11, "head": _dry_head()}]),
                  _ok(id=11), _ok(id=11), blank or empty, _ok(id=11), audited or locked],
        "/v1/vouchers/load": [_ok(head=_dry_head())],
        _VERIFY: [_ok(), _ok(), _ok(dry_run=True), verified or _ok(verified_by="张三"), _ok(), _ok(), _ok(), _ok()],
        _DELETE: [_ok(deleted=True) for _ in range(3)],
    })


def _sql(heads: list[str] | None = None, **over: str) -> _Sql:
    v = {"cols": _COLS, "absent": "ROW:chdefine99\n", "gone": "ROW:0|0\n", "by_line": "ROW:11|\n", **over}
    return _Sql([
        ("LOWER(c.name) IN", [v["cols"]]),
        ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
        ("MIN(d.iSOsID)", ["ROW:31\n"]),
        ("MIN(x.iDLsID)", ["ROW:41\n"]),
        ("FROM (VALUES", [v["absent"]]),
        ("N'|' + CASE WHEN OBJECT_ID", [v["gone"]]),
        ("WHERE b.iDLsID = 41", [v["by_line"]]),
        ("LEFT JOIN dbo.rdrecord32_extradefine", heads if heads is not None else list(_HEADS)),
    ])


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(m.os, "urandom", return_value=bytes((0xAB, 0xCD))):
        return m.sale_out_hdefine_update(_env(client), _SPEC, _STEP)


def _sent(client: _Replay, route: str) -> list[dict]:
    return [fields for one, fields in client.calls if one == route]


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_and_routes(self) -> None:
        (spec,) = m.sale_out_hdefine_cases()
        self.assertEqual(spec.name, "sale-out-hdefine-update")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(spec.requires_login)
        for route in (_UPDATE, _VERIFY, "/v1/vouchers/load", "/v1/vouchers/generate"):
            self.assertIn(route, spec.routes)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("w:sale_out", spec.tags)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in sale_out_hdefine_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        text = out_head_sql("7", [("chdefine5", "number"), ("chdefine8", "date")])
        self.assertIn("x.chdefine5", text)
        self.assertIn("h.cHandler", text)
        self.assertIn("x.ID = h.ID WHERE h.ID = 7", text)
        self.assertIn("N'chdefine5', N'chdefine6', N'chdefine7', N'chdefine8'", out_cols_sql())
        self.assertIn("OBJECT_ID(N'dbo.rdrecord32_extradefine', N'U')", out_cols_sql())
        self.assertIn("COL_LENGTH(N'dbo.rdrecord32_extradefine', n.c)", out_absent_sql())
        self.assertIn("x.ID = 7", out_gone_sql("7"))
        self.assertIn("b.iDLsID = 5", outs_by_line_sql("5"))

    def test_sql_refuses_bad_ids_and_columns(self) -> None:
        calls = (
            lambda: out_gone_sql("0"),
            lambda: out_gone_sql("1 OR 1=1"),
            lambda: outs_by_line_sql("x"),
            lambda: out_head_sql("x", [("chdefine5", "number")]),
            lambda: out_head_sql("7", []),
            lambda: out_head_sql("7", [("chdefine5; --", "number")]),
            lambda: out_head_sql("7", [("cbdefine5", "number")]),
            lambda: out_head_sql("7", [("chdefine5", "")]),
        )
        for call in calls:
            with self.assertRaises(ValueError):
                call()


class ReplayTests(unittest.TestCase):
    def test_pass_writes_reads_back_verifies_and_unverifies(self) -> None:
        client = _client()
        status, note = _run(client, _sql())
        self.assertEqual(status, "PASS", note)
        self.assertIn("改了 chdefine5=1234.5、chdefine6=10、chdefine7=2468.5、chdefine8=1220", note)
        self.assertIn("缺列 chdefine99 400", note)
        self.assertIn("审核（张三）、已审核再改 409、弃审", note)
        updates = _sent(client, _UPDATE)
        self.assertEqual(len(updates), 7)
        self.assertEqual(updates[0]["head"], {"chdefine99": "1"})
        self.assertEqual(updates[1]["head"], _VALUES)
        self.assertIs(updates[1]["dry_run"], True)
        self.assertTrue(updates[2]["idempotency_key"].startswith("e2e-sohd-"))
        self.assertEqual(updates[3], updates[2])
        self.assertEqual(updates[4]["head"], {"chdefine5": ""})
        self.assertEqual(updates[5]["head"], {"chdefine5": "", "cmemo": "CO桥回归"})
        self.assertEqual(updates[6]["head"], {"chdefine5": "1234.5"})
        verifies = [(one["type"], one["action"], one.get("dry_run")) for one in _sent(client, _VERIFY)]
        self.assertEqual(verifies, [
            ("sale_order", "verify", None), ("dispatch", "verify", None), ("sale_out", "verify", True),
            ("sale_out", "verify", None), ("sale_out", "unverify", None), ("dispatch", "unverify", None),
            ("sale_order", "unverify", None),
        ])
        deletes = [one["type"] for one in _sent(client, _DELETE)]
        self.assertEqual(deletes, ["sale_out", "dispatch", "sale_order"])

    def test_whole_numbers_and_text_columns(self) -> None:
        cols = "ROW:chdefine5|decimal|0|0\nROW:chdefine6|nvarchar|2|0\n"
        heads = ["ROW:||\n"] * 3 + ["ROW:|1234|10\n"] * 4 + ["ROW:张三|1234|10\n", "ROW:|1234|10\n"]
        client = _client()
        client.answers["/v1/vouchers/load"] = [_ok(head={"chdefine5": "1234.000", "chdefine6": "10"})]
        client.answers[_UPDATE][1] = _ok(dry_run=True, docs=[{"type": "sale_out", "head": {"chdefine5": 1234, "chdefine6": "10"}}])
        status, note = _run(client, _sql(heads, cols=cols))
        self.assertEqual(status, "PASS", note)
        self.assertIn("账套没有 chdefine7、chdefine8，未测", note)
        self.assertEqual(_sent(client, _UPDATE)[2]["head"], {"chdefine5": "1234", "chdefine6": "10"})

    def test_not_applicable_without_columns(self) -> None:
        status, note = _run(_Replay({}), _sql(cols=""))
        self.assertEqual(status, "N/A")
        self.assertIn("rdrecord32_extradefine", note)

    def test_fail_when_preview_writes(self) -> None:
        status, note = _run(_client(), _sql([_EMPTY, _EMPTY, _FILLED]))
        self.assertEqual(status, "FAIL")
        self.assertIn("库里 chdefine5 应为 空", note)

    def test_fail_when_store_differs(self) -> None:
        wrong = "ROW:|1234.5|10|2468.4|1220\n"
        status, note = _run(_client(), _sql([_EMPTY, _EMPTY, _EMPTY, wrong]))
        self.assertEqual(status, "FAIL")
        self.assertIn("库里 chdefine7 应为 2468.5", note)

    def test_fail_when_blank_is_accepted(self) -> None:
        status, note = _run(_client(blank=_ok(id=11)), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("只给空串的 chdefine5 应 400", note)

    def test_fail_when_audited_update_is_accepted(self) -> None:
        client = _client(audited=_ok(id=11))
        status, note = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("已审核出库单再改应 409", note)
        # 弃审仍在清理里做，先于删除出库单。
        order = [(route, one["type"], one.get("action")) for route, one in client.calls[-6:-4]]
        self.assertEqual(order, [(_VERIFY, "sale_out", "unverify"), (_DELETE, "sale_out", None)])

    def test_fail_when_verifier_differs(self) -> None:
        heads = list(_HEADS)
        heads[7] = _VERIFIED.replace("张三", "李四")
        status, note = _run(_client(), _sql(heads))
        self.assertEqual(status, "FAIL")
        self.assertIn("审核人应为响应的 张三", note)

    def test_fail_when_rows_remain_after_cleanup(self) -> None:
        status, note = _run(_client(), _sql(gone="ROW:0|1\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("仍有残留", note)

    def test_fail_when_dry_docs_lack_the_value(self) -> None:
        client = _client()
        client.answers[_UPDATE][1]["docs"][0]["head"]["chdefine6"] = ""
        status, note = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("预演 docs", note)

    def test_ambiguous_generate_is_reconciled_and_cleaned(self) -> None:
        # 出库单生单 504：响应没有 id，出库单其实已落库；清理前按发货行找到并删除，再弃审删除发货单、订单、核对无残留。
        client = _client(made=U8CoError(504, "outcome_unknown", "已保存但未能确定单据标识"))
        status, note = _run(client, _sql(by_line="ROW:11|\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("对账找出未登记的出库单 11", note)
        deletes = [(one["type"], one["id"]) for one in _sent(client, _DELETE)]
        self.assertEqual(deletes, [("sale_out", 11), ("dispatch", 9), ("sale_order", 1)])

    def test_failed_unverify_is_requeued_before_delete(self) -> None:
        # 弃审 504：出库单仍已审核；清理前对账补登记弃审，弃审先于删除出库单，之后照常清理。
        client = _client()
        client.answers[_VERIFY][4] = U8CoError(504, "outcome_unknown", "弃审结果不明")
        status, note = _run(client, _sql(by_line="ROW:11|张三\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("已审核未登记弃审的出库单 11", note)
        order = [(route, one["type"], one.get("action")) for route, one in client.calls[-6:]]
        self.assertEqual(order, [(_VERIFY, "sale_out", "unverify"), (_DELETE, "sale_out", None),
                                 (_VERIFY, "dispatch", "unverify"), (_DELETE, "dispatch", None),
                                 (_VERIFY, "sale_order", "unverify"), (_DELETE, "sale_order", None)])

    def test_ambiguous_verify_is_unverified_before_delete(self) -> None:
        # 审核 504：U8 其实已审核；清理前补登记弃审，弃审先于删除出库单。
        client = _client(verified=U8CoError(504, "outcome_unknown", "审核结果不明"))
        status, note = _run(client, _sql(by_line="ROW:11|张三\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("已审核未登记弃审的出库单 11", note)
        order = [(route, one["type"], one.get("action")) for route, one in client.calls[-6:]]
        self.assertEqual(order, [(_VERIFY, "sale_out", "unverify"), (_DELETE, "sale_out", None),
                                 (_VERIFY, "dispatch", "unverify"), (_DELETE, "dispatch", None),
                                 (_VERIFY, "sale_order", "unverify"), (_DELETE, "sale_order", None)])


if __name__ == "__main__":
    unittest.main()
