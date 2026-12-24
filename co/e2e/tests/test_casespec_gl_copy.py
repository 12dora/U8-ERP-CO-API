"""总账复制凭证用例 `gl-voucher-copy*` 的登记、标签和离线核对（假桥按 U8 规则应答）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import gl_copy, ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.gl_copy import GL_COPY_OPS, gl_copy_cases
from co.e2e.casespec.gl_voucher_sql import cash_flow_ready_sql, gl_key
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("gl-voucher-copy", "gl-voucher-copy-ar-origin", "gl-voucher-copy-void", "gl-voucher-copy-bad-body")
_ENV = SimpleNamespace(today="2026-09-28", operator_name="甲", bag={})


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _line(account: str, debit: float, credit: float, flows: list | None = None) -> dict:
    return {
        "account": account, "digest": "办公费", "debit": debit, "credit": credit, "debit_fc": 0.0, "credit_fc": 0.0,
        "qty_debit": 0.0, "qty_credit": 0.0, "currency": "", "rate": None, "dept": "", "person": "", "customer": "",
        "supplier": "", "item_class": "", "item": "", "settle": "", "doc_no": "", "doc_date": "",
        "cash_flow": flows or [],
    }  # fmt: skip


def _voucher(**head: object) -> dict:
    base = {
        "posted": False, "void": False, "error": False, "checker": "", "cashier": "", "maker": "甲",
        "source_system": "", "source_sign": "", "source_no": "", "out_no": "", "blue_out_no": "",
    }  # fmt: skip
    base.update(head)
    flow = [{"item": "07", "debit": 100.0, "credit": 0.0}]
    lines = [_line("660201", 100.0, 0.0, flow), _line("1002", 0.0, 100.0)]
    return {"ok": True, "voucher": base, "lines": lines}


class GlCopyCatalogTests(unittest.TestCase):
    def test_cases_registered_with_tags(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in gl_copy_cases()}
        self.assertEqual(tuple(cases), _NAMES)
        for name in _NAMES:
            self.assertIn(name, names)
        for name in _NAMES[:3]:
            self.assertIn("gl", cases[name].tags)
            self.assertTrue(cases[name].requires_login)
            self.assertIn("/v1/gl/vouchers/copy", cases[name].routes)
            self.assertTrue(ops_run.has_op(cases[name].steps[0].sql_name))
        self.assertEqual(set(GL_COPY_OPS), {"gl_copy_cycle", "gl_copy_void", "gl_copy_ar_origin"})
        bad = cases["gl-voucher-copy-bad-body"]
        self.assertEqual(bad.tags, frozenset(("probe",)))
        self.assertFalse(bad.requires_login)
        self.assertEqual((bad.steps[0].status, bad.steps[0].code), (400, "bad_request"))

    def test_bridge_and_api_files_pick_the_case(self) -> None:
        catalog = list(known_names())
        for path in ("co/bridge/src/GlCopy.cs", "api/u8co_api/co_models_gl_copy.py"):
            self.assertIn("gl-voucher-copy", select_changed([path], catalog), path)


class GlCopyCheckTests(unittest.TestCase):
    def test_new_voucher_matching_the_source_passes(self) -> None:
        self.assertEqual(gl_copy._new_problem(_ENV, _voucher(), _voucher()), "")

    def test_new_voucher_with_origin_or_audit_state_fails(self) -> None:
        for head, word in (
            ({"out_no": "AR0000000900001"}, "out_no"),
            ({"source_system": "AR"}, "source_system"),
            ({"checker": "乙"}, "审核"),
            ({"posted": True}, "未记账"),
            ({"maker": "丙"}, "制单人"),
        ):
            with self.subTest(head=head):
                self.assertIn(word, gl_copy._new_problem(_ENV, _voucher(), _voucher(**head)))

    def test_changed_line_or_cash_flow_fails(self) -> None:
        new = _voucher()
        new["lines"][1]["credit"] = 99.0
        self.assertIn("第 2 行", gl_copy._new_problem(_ENV, _voucher(), new))
        new = _voucher()
        new["lines"][0]["cash_flow"] = []
        self.assertIn("现金流量", gl_copy._new_problem(_ENV, _voucher(), new))
        new = _voucher()
        new["lines"].pop()
        self.assertIn("行", gl_copy._new_problem(_ENV, _voucher(), new))

    def test_created_needs_the_right_count(self) -> None:
        payload = {"period": 9, "sign": "付", "created": [{"no": 5}, {"no": 6}]}
        self.assertEqual([key.no for key in gl_copy._created(payload, 2)], [5, 6])
        with self.assertRaises(gl_copy._Fail):
            gl_copy._created(payload, 1)
        with self.assertRaises(gl_copy._Fail):
            gl_copy._created({"period": 9, "sign": "付", "created": [{"no": 5}, {"no": 5}]}, 2)


class GlCashFlowPreconditionTests(unittest.TestCase):
    def test_only_a_proven_missing_precondition_is_na(self) -> None:
        for cell, word in (("1|1", ""), ("0|1", "bXJLL"), ("1|0", "bCashItem"), ("1|?", ""), ("", "")):
            with self.subTest(cell=cell), mock.patch.object(gl_copy, "run_guarded", return_value=f"ROW:{cell}\n"):
                reason = gl_copy.cash_flow_na(_ENV, CaseSpec("c", "c"))
                self.assertIn(word, reason)
                self.assertEqual(bool(reason), bool(word))

    def test_precondition_sql_is_read_only_and_allowed(self) -> None:
        sql = cash_flow_ready_sql("2026", "1002")
        self.assertEqual(sql_block_reason(sql), "")
        self.assertIn("bXJLL", sql)
        with self.assertRaises(ValueError):
            cash_flow_ready_sql("2026", "1002'")

    def test_copy_cycle_na_writes_nothing(self) -> None:
        with mock.patch.object(gl_copy, "cash_flow_na", return_value="未启用"), mock.patch.object(gl_copy, "_send") as send:
            self.assertEqual(gl_copy.gl_copy_cycle(_ENV, CaseSpec("c", "c"), Step("custom")), ("N/A", "未启用"))
        send.assert_not_called()


class GlCopyVoidReplayTests(unittest.TestCase):
    def _run(self, copy_reply: tuple[int, dict]) -> tuple[str, str]:
        calls: list[str] = []
        src = gl_key(9, "转", 3)

        def send(_env, op: str, _body: dict) -> tuple[int, dict]:
            calls.append(op)
            if op == "copy":
                return copy_reply
            if op == "load":
                return (404, {"code": "not_found"}) if "delete" in calls else (200, {"ok": True})
            return 200, {"ok": True}

        with mock.patch.object(gl_copy, "_send", send), mock.patch.object(gl_copy, "_create", return_value=src):
            result = gl_copy.gl_copy_void(_ENV, CaseSpec("c", "c"), Step("custom"))
        self.assertEqual(calls[:2], ["void", "copy"])
        self.assertEqual(calls[-1], "load")
        return result

    def test_void_source_refused_passes(self) -> None:
        verdict, note = self._run((409, {"code": "state_mismatch", "message": "作废凭证不能复制"}))
        self.assertEqual(verdict, "PASS", note)

    def test_copy_accepted_fails(self) -> None:
        verdict, _note = self._run((200, {"ok": True}))
        self.assertEqual(verdict, "FAIL")


if __name__ == "__main__":
    unittest.main()
