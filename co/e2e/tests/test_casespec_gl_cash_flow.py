"""总账现金流量录入用例 `gl-voucher-cash-flow*` 的登记、标签和离线核对（假桥按 U8 规则应答）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import gl_cash_flow, gl_copy, ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.gl_cash_flow import GL_CASH_FLOW_OPS, gl_cash_flow_cases
from co.e2e.casespec.gl_voucher_sql import gl_key
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.tests import support

_NAMES = ("gl-voucher-cash-flow", "gl-voucher-cash-flow-void", "gl-voucher-cash-flow-closed", "gl-voucher-cash-flow-bad-body")
_ENV = SimpleNamespace(today="2026-09-28", operator_name="甲", bag={})
_KEY = gl_key(9, "付", 7)


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _FakeGl:
    """一张银行凭证：第 1 行费用 1.00（带现金流量），第 2 行银行。按 U8 规则核对合计、拒绝作废凭证。"""

    def __init__(self, reject_all: bool = False, leaky_dry: bool = False) -> None:
        self.flows = [("07", 1.0)]
        self.void = False
        self.deleted = False
        self.reject_all = reject_all
        self.leaky_dry = leaky_dry
        self.calls: list[str] = []

    def send(self, _env, op: str, body: dict) -> tuple[int, dict]:
        self.calls.append(op)
        if op == "load":
            return (404, {"code": "not_found"}) if self.deleted else (200, self._voucher())
        if op == "void":
            self.void = True
        if op == "delete":
            self.deleted = True
        if op == "cash_flow":
            return self._cash_flow(body)
        return 200, {"ok": True}

    def _voucher(self) -> dict:
        flows = [{"item": item, "debit": amount, "credit": 0.0} for item, amount in self.flows]
        lines = [
            {"entry": 1, "account": "801", "debit": 1.0, "credit": 0.0, "cash_flow": flows},
            {"entry": 2, "account": "802", "debit": 0.0, "credit": 1.0, "cash_flow": []},
        ]
        return {"ok": True, "voucher": {"void": self.void}, "lines": lines}

    def _cash_flow(self, body: dict) -> tuple[int, dict]:
        if self.void:
            return 409, {"code": "state_mismatch", "message": "作废凭证不能录入现金流量"}
        rows = [(flow["item"], flow["debit"]) for line in body["lines"] for flow in line["cash_flow"]]
        if self.reject_all or (rows and round(sum(amount for _item, amount in rows), 2) != 1.0):
            return 409, {"code": "u8_rejected", "message": "U8 拒绝保存现金流量：你能录入的现金流量合计金额…"}
        if body.get("dry_run"):
            if self.leaky_dry:
                self.flows = rows
            return 200, {"ok": True, "dry_run": True, "mode": "rollback"}
        self.flows = rows
        return 200, {"ok": True, "entries": len(body["lines"]), "rows": len(rows)}


def _run(fake: _FakeGl, func) -> tuple[str, str]:
    with (
        mock.patch.object(gl_cash_flow, "_send", fake.send),
        mock.patch.object(gl_copy, "_send", fake.send),
        mock.patch.object(gl_cash_flow, "_create", return_value=_KEY),
        mock.patch.object(gl_cash_flow, "cash_item", return_value="07"),
        mock.patch.object(gl_cash_flow, "cash_flow_na", return_value=""),
    ):
        return func(_ENV, CaseSpec("c", "c"), Step("custom"))


class GlCashFlowCatalogTests(unittest.TestCase):
    def test_cases_registered_with_tags(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in gl_cash_flow_cases()}
        self.assertEqual(tuple(cases), _NAMES)
        for name in _NAMES:
            self.assertIn(name, names)
            self.assertIn("/v1/gl/vouchers/cash_flow", cases[name].routes)
        for name in _NAMES[:3]:
            self.assertIn("gl", cases[name].tags)
            self.assertTrue(cases[name].requires_login)
            self.assertTrue(ops_run.has_op(cases[name].steps[0].sql_name))
        self.assertEqual(set(GL_CASH_FLOW_OPS), {"gl_cash_flow_cycle", "gl_cash_flow_void", "gl_cash_flow_closed"})
        bad = cases["gl-voucher-cash-flow-bad-body"]
        self.assertEqual(bad.tags, frozenset(("probe",)))
        self.assertFalse(bad.requires_login)
        self.assertEqual((bad.steps[0].status, bad.steps[0].code), (400, "bad_request"))

    def test_bridge_and_api_files_pick_the_case(self) -> None:
        catalog = list(known_names())
        for path in (
            "co/bridge/src/GlCashFlow.cs",
            "co/bridge/src/ComIface.cs",
            "api/u8co_api/co_models_gl_cash_flow.py",
        ):
            self.assertIn("gl-voucher-cash-flow", select_changed([path], catalog), path)


class GlCashFlowReplayTests(unittest.TestCase):
    def test_cycle_passes_and_cleans_up(self) -> None:
        fake = _FakeGl()
        verdict, note = _run(fake, gl_cash_flow.gl_cash_flow_cycle)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(fake.flows, [])
        self.assertEqual(fake.calls.count("cash_flow"), 5)
        self.assertTrue(fake.deleted)

    def test_cycle_fails_when_u8_rejects_and_still_cleans_up(self) -> None:
        fake = _FakeGl(reject_all=True)
        verdict, _note = _run(fake, gl_cash_flow.gl_cash_flow_cycle)
        self.assertEqual(verdict, "FAIL")
        self.assertTrue(fake.deleted)

    def test_cycle_fails_when_dry_run_leaks(self) -> None:
        fake = _FakeGl(leaky_dry=True)
        verdict, note = _run(fake, gl_cash_flow.gl_cash_flow_cycle)
        self.assertEqual(verdict, "FAIL")
        self.assertIn("预演", note)
        self.assertTrue(fake.deleted)

    def test_void_refused_passes(self) -> None:
        fake = _FakeGl()
        verdict, note = _run(fake, gl_cash_flow.gl_cash_flow_void)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(fake.calls[1:3], ["void", "cash_flow"])
        self.assertTrue(fake.deleted)

    def test_cash_flow_not_enabled_is_na_without_writing(self) -> None:
        for func in (gl_cash_flow.gl_cash_flow_cycle, gl_cash_flow.gl_cash_flow_void):
            fake = _FakeGl()
            with mock.patch.object(gl_cash_flow, "_send", fake.send), mock.patch.object(
                gl_cash_flow, "cash_flow_na", return_value="未启用"
            ):
                self.assertEqual(func(_ENV, CaseSpec("c", "c"), Step("custom")), ("N/A", "未启用"))
            self.assertEqual(fake.calls, [])

    def test_closed_without_voucher_is_na(self) -> None:
        with mock.patch.object(gl_cash_flow, "run_guarded", return_value=""):
            verdict, _note = gl_cash_flow.gl_cash_flow_closed(_ENV, CaseSpec("c", "c"), Step("custom"))
        self.assertEqual(verdict, "N/A")

    def test_closed_sends_dry_run_and_wants_period_closed(self) -> None:
        sent: list[dict] = []

        def send(_env, _op: str, body: dict) -> tuple[int, dict]:
            sent.append(body)
            return 409, {"code": "period_closed", "message": "该月份总账已结账，不能修改现金流量"}

        with (
            mock.patch.object(gl_cash_flow, "run_guarded", return_value="ROW:3|转|12"),
            mock.patch.object(gl_cash_flow, "first_cell", return_value="3|转|12"),
            mock.patch.object(gl_cash_flow, "_send", send),
        ):
            verdict, note = gl_cash_flow.gl_cash_flow_closed(_ENV, CaseSpec("c", "c"), Step("custom"))
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(sent, [{"period": 3, "sign": "转", "no": 12, "lines": [], "dry_run": True}])


if __name__ == "__main__":
    unittest.main()
