"""汇兑损益结转 `gl-transfer-fx-*` 用例的登记、标签、SQL 形状和离线核对（假桥按 U8 规则应答）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import gl_copy, gl_fx, ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.gl_fx import GL_FX_OPS, gl_fx_cases
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.tests import support

_NAMES = ("gl-transfer-fx-cycle", "gl-transfer-fx-bad-body")
_ENV = SimpleNamespace(today="2026-09-30", operator_name="甲", bag={}, client=None)
_LINES = [
    {"entry": 1, "account": "801", "debit": 0.31, "credit": 0, "currency": "USD", "fc_amount": 0, "rate": 6.78},
    {"entry": 2, "account": "803", "debit": 0, "credit": 0.31, "currency": "", "fc_amount": 0, "rate": 0},
]


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _FakeBridge:
    """一个期间：没有汇兑损益凭证时可结转（分录 _LINES）；生成后再结转 409；只给零余额科目时 409。"""

    def __init__(self, missing_rate: bool = False, refuse: tuple | None = None) -> None:
        self.missing_rate = missing_rate
        self.refuse = refuse
        self.voucher: dict | None = None
        self.calls: list[str] = []

    def invoke(self, _client, route: str, fields: dict) -> tuple[int, dict]:
        if route == gl_fx._ARC_CREATE:
            self.calls.append("rate")
            self.missing_rate = False
            return 200, {"ok": True, "code": fields["code"]}
        dry = fields.get("dry_run") is True
        self.calls.append("fx" + (":dry" if dry else ""))
        if self.refuse:
            return self.refuse
        if self.missing_rate:
            return 409, {"code": "state_mismatch", "message": "本期没有调整汇率（USD），请先在 U8 汇率档案里录入"}
        if fields.get("accounts") or self.voucher:
            return 409, {"code": "state_mismatch", "message": "所选科目余额为零，没有生成转账凭证"}
        if dry:
            detail = {"transfer": {"kind": "fx", "sign": "转", "no": 198, "lines": _LINES, "count": 2}}
            return 200, {"ok": True, "dry_run": True, "mode": "validate", "detail": detail}
        self.voucher = {"period": 9, "sign": "转", "no": 198}
        return 200, dict(self.voucher, ok=True, kind="fx", lines=_LINES, count=2)

    def send(self, _env, op: str, body: dict) -> tuple[int, dict]:
        self.calls.append(op)
        if op == "load":
            if self.voucher is None:
                return 404, {"code": "not_found"}
            head = {"source_sign": "汇兑损益", "out_no": "GL0000000000001"}
            return 200, {"ok": True, "voucher": head, "lines": _LINES}
        if op == "delete":
            self.voucher = None
        return 200, {"ok": True}


def _sql(query: str, _label: str = "") -> str:
    if "itype = 3" in query:
        return "ROW:USD|6.78000000\n"
    return "ROW:801\nROW:802\n"


def _run(fake: _FakeBridge) -> tuple[str, str]:
    with (
        mock.patch.object(gl_fx, "invoke", fake.invoke),
        mock.patch.object(gl_fx, "auth_fields", side_effect=lambda _env: {"acc": "801"}),
        mock.patch.object(gl_fx, "run_guarded", lambda _env, query, label: _sql(query, label)),
        mock.patch.object(gl_copy, "_send", fake.send),
    ):
        return gl_fx.gl_transfer_fx_cycle(_ENV, CaseSpec("c", "c"), Step("custom"))


class GlFxCatalogTests(unittest.TestCase):
    def test_cases_registered_with_tags(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in gl_fx_cases()}
        self.assertEqual(tuple(cases), _NAMES)
        for name in _NAMES:
            self.assertIn(name, names)
        cycle = cases["gl-transfer-fx-cycle"]
        self.assertIn("gl", cycle.tags)
        self.assertIn("new:gl:转", cycle.tags)
        self.assertTrue(cycle.requires_login)
        self.assertTrue(ops_run.has_op(cycle.steps[0].sql_name))
        self.assertEqual(set(GL_FX_OPS), {"gl_transfer_fx_cycle"})
        bad = cases["gl-transfer-fx-bad-body"]
        self.assertEqual(bad.tags, frozenset(("probe",)))
        self.assertEqual((bad.steps[0].status, bad.steps[0].code), (400, "bad_request"))

    def test_bridge_and_api_files_pick_the_cases(self) -> None:
        catalog = list(known_names())
        for path in ("co/bridge/src/GlFx.cs", "co/bridge/src/GlFxSave.cs", "api/u8co_api/co_models_gl_fx.py"):
            self.assertIn("gl-transfer-fx-cycle", select_changed([path], catalog), path)

    def test_sql_shapes(self) -> None:
        rate = gl_fx.rate_sql(2026, 9)
        self.assertIn("e.itype = 3", rate)
        self.assertIn("e.iperiod < 9", rate)
        accounts = gl_fx.accounts_sql(2026)
        self.assertIn("ISNULL(c.cother, N'') = N''", accounts)
        self.assertIn("c.bend = 1", accounts)


class GlFxReplayTests(unittest.TestCase):
    def test_cycle_passes_and_cleans_up(self) -> None:
        fake = _FakeBridge()
        verdict, note = _run(fake)
        self.assertEqual(verdict, "PASS", note)
        self.assertIsNone(fake.voucher)
        self.assertEqual(fake.calls.count("fx:dry"), 2)
        self.assertEqual(fake.calls.count("fx"), 2)
        self.assertIn("零余额科目 409", note)

    def test_missing_rate_is_added_once(self) -> None:
        fake = _FakeBridge(missing_rate=True)
        verdict, note = _run(fake)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(fake.calls.count("rate"), 1)
        self.assertIn("补录", note)

    def test_tier2_refusal_is_na(self) -> None:
        fake = _FakeBridge(refuse=(403, {"code": "test_account_only"}))
        verdict, _note = _run(fake)
        self.assertEqual(verdict, "N/A")
        self.assertNotIn("fx", fake.calls)

    def test_closed_period_is_na(self) -> None:
        fake = _FakeBridge(refuse=(409, {"code": "period_closed", "message": "该期间总账已结账，不能结转汇兑损益"}))
        verdict, _note = _run(fake)
        self.assertEqual(verdict, "N/A")
