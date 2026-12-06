"""发货单修改表头扩展自定义项再审核（dispatch_hdefine_update）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import dispatch_hdefine_update as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.dispatch_hdefine_update_sql import (
    absent_col_sql,
    by_line_sql,
    cols_sql,
    dispatch_hdefine_samples,
    gone_sql,
    head_col,
    head_sql,
    mod_col_sql,
    mod_time_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_PICK = "ROW:C900001|01|D01|P900001|A01|01\n"
_TODAY = "2026-10-03"
_COLS = (
    "ROW:chdefine1|nvarchar|120|0\nROW:chdefine2|varchar|6|0\nROW:chdefine3|decimal|0|2\nROW:chdefine4|datetime|0|3\n"
)
_VALUES = {"chdefine1": "DEMO-ABCD1", "chdefine2": "DEMO-A", "chdefine3": "1.5", "chdefine4": _TODAY}
_EMPTY = "ROW:||||\n"
_FILLED = f"ROW:|DEMO-ABCD1|DEMO-A|1.50|{_TODAY}\n"
_VERIFIED = f"ROW:张三|DEMO-ABCD1|DEMO-A|1.50|{_TODAY}\n"
_MOD = f"ROW:{_TODAY} 10:00:00.123\n"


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
    return {"cDLCode": "0000000001", "chDefine1": "DEMO-ABCD1", "chdefine2": "DEMO-A", "chdefine3": "1.500000",
            "chdefine4": _TODAY + " 00:00:00"}


def _client(verify_dry: object = None, blank: object = None, made: object = None, verified: object = None) -> _Replay:
    missing = U8CoError(400, "bad_request", "账套没有扩展自定义项 chdefine99（表 DispatchList_extradefine）")
    empty = U8CoError(400, "bad_request", "没有要修改的内容")
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        "/v1/vouchers/generate": [made or _ok(id=9, lines=1)],
        _UPDATE: [missing, _ok(dry_run=True, docs=[{"type": "dispatch", "id": 9, "head": _dry_head()}]),
                  _ok(id=9), _ok(id=9), blank or empty],
        "/v1/vouchers/load": [_ok(head=_dry_head())],
        _VERIFY: [_ok(), verify_dry or _ok(dry_run=True), verified or _ok(verified_by="张三"), _ok(), _ok()],
        "/v1/vouchers/delete": [_ok(deleted=True) for _ in range(2)],
    })


def _sql(heads: list[str] | None = None, **over: str) -> _Sql:
    v = {"cols": _COLS, "absent": "ROW:chdefine99\n", "gone": "ROW:0|0\n", "by_line": "ROW:9|\n", "mod_col": "ROW:1\n",
         "mod2": _MOD, **over}
    rows = heads if heads is not None else [_EMPTY, _EMPTY, _EMPTY, _FILLED, _FILLED, _FILLED, _FILLED, _VERIFIED]
    return _Sql([
        ("LOWER(c.name) IN", [v["cols"]]),
        ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
        ("MIN(d.iSOsID)", ["ROW:31\n"]),
        ("FROM (VALUES", [v["absent"]]),
        ("N'|' + CASE WHEN OBJECT_ID", [v["gone"]]),
        ("WHERE b.iSOsID = 31", [v["by_line"]]),
        ("N'dmodifysystime') IS NULL", [v["mod_col"], v["mod_col"]]),
        ("h.dmodifysystime, 121", [_MOD, v["mod2"]]),
        ("LEFT JOIN dbo.DispatchList_extradefine", rows),
    ])


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(m.os, "urandom", return_value=bytes((0xAB, 0xCD))):
        return m.dispatch_hdefine_update(_env(client), _SPEC, _STEP)


def _sent(client: _Replay, route: str) -> list[dict]:
    return [fields for one, fields in client.calls if one == route]


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_and_routes(self) -> None:
        (spec,) = m.dispatch_hdefine_cases()
        self.assertEqual(spec.name, "dispatch-hdefine-update")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(spec.requires_login)
        self.assertIn(_UPDATE, spec.routes)
        self.assertIn(_VERIFY, spec.routes)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("w:dispatch", spec.tags)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in dispatch_hdefine_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        text = head_sql("7", [("chdefine1", "text"), ("chdefine4", "date")])
        self.assertIn("x.chdefine1", text)
        self.assertIn("CONVERT(varchar(10), x.chdefine4, 23)", text)
        self.assertIn("h.DLID = 7", text)
        self.assertIn("N'chdefine1', N'chdefine2', N'chdefine3', N'chdefine4'", cols_sql())
        self.assertIn("c.scale", cols_sql())
        self.assertIn("N'chdefine99'", absent_col_sql())
        self.assertIn("x.DLID = 7", gone_sql("7"))
        self.assertIn("b.iSOsID = 5", by_line_sql("5"))
        self.assertIn("N'dmodifysystime'", mod_col_sql())
        self.assertIn("h.DLID = 7", mod_time_sql("7"))

    def test_sql_refuses_bad_ids_and_columns(self) -> None:
        calls = (
            lambda: gone_sql("0"),
            lambda: gone_sql("1 OR 1=1"),
            lambda: by_line_sql("x"),
            lambda: mod_time_sql("0"),
            lambda: head_sql("x", [("chdefine1", "text")]),
            lambda: head_sql("7", []),
            lambda: head_sql("7", [("chdefine1; --", "text")]),
            lambda: head_sql("7", [("cbdefine1", "text")]),
            lambda: head_sql("7", [("chdefine1", "")]),
        )
        for call in calls:
            with self.assertRaises(ValueError):
                call()

    def test_column_names(self) -> None:
        self.assertEqual(head_col(" chDefine12 "), "chdefine12")
        for bad in ("chdefine0", "chdefine04", "chdefine100", "cbdefine5", ""):
            self.assertEqual(head_col(bad), "", bad)


class ReplayTests(unittest.TestCase):
    def test_pass_writes_reads_back_and_verifies(self) -> None:
        client = _client()
        status, note = _run(client, _sql())
        self.assertEqual(status, "PASS", note)
        self.assertIn("改了 chdefine1、chdefine2、chdefine3、chdefine4", note)
        self.assertIn("缺列 chdefine99 400", note)
        self.assertIn("审核（张三）后列值不变", note)
        self.assertIn("重放同一张、修改时间不变", note)
        updates = _sent(client, _UPDATE)
        self.assertEqual(len(updates), 5)
        self.assertEqual(updates[0]["head"], {"chdefine99": "DEMO-001"})
        self.assertEqual(updates[1]["head"], _VALUES)
        self.assertIs(updates[1]["dry_run"], True)
        self.assertNotIn("idempotency_key", updates[1])
        self.assertTrue(updates[2]["idempotency_key"].startswith("e2e-dlhd-"))
        self.assertEqual(updates[3], updates[2])
        self.assertEqual(updates[4]["head"], {"chdefine1": ""})
        verifies = [(one["type"], one["action"], one.get("dry_run")) for one in _sent(client, _VERIFY)]
        self.assertEqual(verifies, [("sale_order", "verify", None), ("dispatch", "verify", True), ("dispatch", "verify", None),
                                    ("dispatch", "unverify", None), ("sale_order", "unverify", None)])
        deletes = [one["type"] for one in _sent(client, "/v1/vouchers/delete")]
        self.assertEqual(deletes, ["dispatch", "sale_order"])

    def test_integer_column_gets_a_whole_number(self) -> None:
        cols = "ROW:chdefine3|numeric|0|0\nROW:chdefine4|int|0|0\n"
        heads = ["ROW:||\n"] * 3 + ["ROW:|2|2\n"] * 4 + ["ROW:张三|2|2\n"]
        client = _client()
        client.answers["/v1/vouchers/load"] = [_ok(head={"chdefine3": "2", "chdefine4": 2})]
        client.answers[_UPDATE][1] = _ok(dry_run=True, docs=[{"type": "dispatch", "head": {"chdefine3": 2, "chdefine4": "2"}}])
        status, note = _run(client, _sql(heads, cols=cols))
        self.assertEqual(status, "PASS", note)
        self.assertIn("账套没有 chdefine1、chdefine2，未测", note)
        self.assertEqual(_sent(client, _UPDATE)[2]["head"], {"chdefine3": "2", "chdefine4": "2"})

    def test_not_applicable_without_columns(self) -> None:
        status, note = _run(_Replay({}), _sql(cols=""))
        self.assertEqual(status, "N/A")
        self.assertIn("DispatchList_extradefine", note)

    def test_fail_when_preview_writes(self) -> None:
        heads = [_EMPTY, _EMPTY, _FILLED]
        status, note = _run(_client(), _sql(heads))
        self.assertEqual(status, "FAIL")
        self.assertIn("库里 chdefine1 应为 空", note)

    def test_fail_when_store_differs(self) -> None:
        wrong = f"ROW:|DEMO-ABCD1|DEMO-A|2|{_TODAY}\n"
        status, note = _run(_client(), _sql([_EMPTY, _EMPTY, _EMPTY, wrong]))
        self.assertEqual(status, "FAIL")
        self.assertIn("库里 chdefine3 应为 1.5", note)

    def test_fail_when_blank_clears_or_is_accepted(self) -> None:
        status, note = _run(_client(blank=_ok(id=9)), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("只给空串的 chdefine1 应 400", note)

    def test_fail_when_verifier_differs(self) -> None:
        heads = [_EMPTY, _EMPTY, _EMPTY, _FILLED, _FILLED, _FILLED, _FILLED, _VERIFIED.replace("张三", "李四")]
        status, note = _run(_client(), _sql(heads))
        self.assertEqual(status, "FAIL")
        self.assertIn("审核人应为响应的 张三", note)

    def test_workflow_skips_verify(self) -> None:
        client = _client(verify_dry=U8CoError(409, "workflow_enabled", "发货单已启用审批流"))
        client.answers[_VERIFY] = [_ok(), client.answers[_VERIFY][1], _ok()]
        status, note = _run(client, _sql([_EMPTY, _EMPTY, _EMPTY, _FILLED, _FILLED, _FILLED]))
        self.assertEqual(status, "PASS", note)
        self.assertIn("启用了审批流，未做审核", note)

    def test_fail_when_rows_remain_after_cleanup(self) -> None:
        status, note = _run(_client(), _sql(gone="ROW:0|1\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("仍有残留", note)

    def test_fail_when_dry_docs_lack_the_value(self) -> None:
        client = _client()
        client.answers[_UPDATE][1]["docs"][0]["head"]["chdefine2"] = ""
        status, note = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("预演 docs", note)

    def test_fail_when_replay_saves_again(self) -> None:
        status, note = _run(_client(), _sql(mod2=f"ROW:{_TODAY} 10:00:05.000\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("幂等重放不应再保存", note)

    def test_replay_without_modify_column(self) -> None:
        status, note = _run(_client(), _sql(mod_col="ROW:0\n"))
        self.assertEqual(status, "PASS", note)
        self.assertIn("未核对修改时间", note)

    def test_ambiguous_generate_is_reconciled_and_cleaned(self) -> None:
        # 生单 504：响应没有 id，发货单其实已落库；清理前按订单行找到并删除，再删订单、核对无残留。
        client = _client(made=U8CoError(504, "outcome_unknown", "已保存但未能确定单据标识"))
        status, note = _run(client, _sql(by_line="ROW:9|\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("对账找出未登记的发货单 9", note)
        deletes = [(one["type"], one["id"]) for one in _sent(client, "/v1/vouchers/delete")]
        self.assertEqual(deletes, [("dispatch", 9), ("sale_order", 1)])

    def test_ambiguous_verify_is_unverified_before_delete(self) -> None:
        # 审核 504：U8 其实已审核；清理前补登记弃审，弃审先于删除发货单。
        client = _client(verified=U8CoError(504, "outcome_unknown", "审核结果不明"))
        status, note = _run(client, _sql(by_line="ROW:9|张三\n"))
        self.assertEqual(status, "FAIL")
        self.assertIn("已审核未登记弃审的发货单 9", note)
        order = [(route, one["type"], one.get("action")) for route, one in client.calls[-4:]]
        self.assertEqual(order, [(_VERIFY, "dispatch", "unverify"), ("/v1/vouchers/delete", "dispatch", None),
                                 (_VERIFY, "sale_order", "unverify"), ("/v1/vouchers/delete", "sale_order", None)])


if __name__ == "__main__":
    unittest.main()
