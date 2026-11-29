"""凭证整理 `gl-voucher-compact*`、总账选项修改 `gl-options-*` 用例的登记、标签和离线核对（假桥按 U8 规则应答）。
不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import gl_copy, gl_net, ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.gl_net import GL_NET_OPS, gl_net_cases
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.tests import support

_NAMES = (
    "gl-voucher-compact",
    "gl-voucher-compact-closed",
    "gl-voucher-compact-bad-body",
    "gl-options-flip",
    "gl-options-refused",
    "gl-options-bad-body",
)
_ENV = SimpleNamespace(today="2026-09-28", operator_name="甲", bag={}, client=None)


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _bank(_env, _key: str) -> dict:
    lines = [
        {"account": "801", "debit": 1.0, "cash_flow": [{"item": "07", "debit": 1.0}]},
        {"account": "802", "credit": 1.0},
    ]
    return {"head": {"sign": "付", "date": "2026-09-28"}, "lines": lines}


class _FakeGl:
    """一个期间的付字凭证：已有 1..4 号（未记账、连续），新建的接着编号；整理按号码连续重排。"""

    def __init__(self, refuse: dict | None = None, existing: tuple[int, ...] = (1, 2, 3, 4)) -> None:
        self.nos: dict[int, float] = {n: 9.0 for n in existing}
        self.refuse = refuse
        self.calls: list[str] = []

    def send(self, _env, op: str, body: dict) -> tuple[int, dict]:
        self.calls.append(op + (":dry" if body.get("dry_run") else ""))
        if op == "create":
            no = max(self.nos) + 1
            self.nos[no] = float(body["lines"][0]["debit"])
            return 200, {"ok": True, "period": 9, "sign": "付", "no": no}
        if op == "load":
            amount = self.nos.get(body["no"])
            return (404, {"code": "not_found"}) if amount is None else (200, self._voucher(amount))
        if op == "delete":
            self.nos.pop(body["no"], None)
        if op == "compact":
            return self._compact(body)
        return 200, {"ok": True}

    @staticmethod
    def _voucher(amount: float) -> dict:
        flows = [{"item": "07", "debit": amount, "credit": 0.0}]
        lines = [
            {"entry": 1, "account": "801", "debit": amount, "credit": 0.0, "cash_flow": flows},
            {"entry": 2, "account": "802", "debit": 0.0, "credit": amount, "cash_flow": []},
        ]
        return {"ok": True, "voucher": {"void": False}, "lines": lines}

    def _compact(self, body: dict) -> tuple[int, dict]:
        if self.refuse:
            return 409, self.refuse
        order = sorted(self.nos)
        moved = sum(1 for i, no in enumerate(order, 1) if i != no)
        signs = [{"sign": "付", "renumbered": moved, "last_no": len(order)}]
        if body.get("dry_run"):
            return 200, {"ok": True, "dry_run": True, "mode": "validate", "detail": {"compact": {"signs": signs}}}
        self.nos = {i: self.nos[no] for i, no in enumerate(order, 1)}
        return 200, {"ok": True, "fiscal_year": 2026, "period": body["period"], "order": "number", "signs": signs}


def _run(fake: _FakeGl) -> tuple[str, str]:
    with (
        mock.patch.object(gl_net, "_send", fake.send),
        mock.patch.object(gl_copy, "_send", fake.send),
        mock.patch.dict(gl_net.GL_BODIES, {"create_bank": _bank}),
    ):
        return gl_net.gl_compact_cycle(_ENV, CaseSpec("c", "c"), Step("custom"))


class GlNetCatalogTests(unittest.TestCase):
    def test_cases_registered_with_tags(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in gl_net_cases()}
        self.assertEqual(tuple(cases), _NAMES)
        for name in _NAMES:
            self.assertIn(name, names)
        for name in ("gl-voucher-compact", "gl-voucher-compact-closed", "gl-options-flip", "gl-options-refused"):
            self.assertIn("gl", cases[name].tags)
            self.assertTrue(cases[name].requires_login)
            self.assertTrue(ops_run.has_op(cases[name].steps[0].sql_name))
        self.assertEqual(set(GL_NET_OPS), {"gl_compact_cycle", "gl_compact_closed", "gl_options_flip", "gl_options_refused"})
        for name in ("gl-voucher-compact-bad-body", "gl-options-bad-body"):
            self.assertEqual(cases[name].tags, frozenset(("probe",)))
            self.assertEqual((cases[name].steps[0].status, cases[name].steps[0].code), (400, "bad_request"))

    def test_bridge_and_api_files_pick_the_cases(self) -> None:
        catalog = list(known_names())
        for path in ("co/bridge/src/GlCompact.cs", "co/bridge/src/GlNet.cs", "api/u8co_api/co_models_gl_net.py"):
            picked = select_changed([path], catalog)
            self.assertIn("gl-voucher-compact", picked, path)
            self.assertIn("gl-options-flip", picked, path)


class GlCompactReplayTests(unittest.TestCase):
    def test_cycle_passes_and_cleans_up(self) -> None:
        fake = _FakeGl()
        verdict, note = _run(fake)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(sorted(fake.nos), [1, 2, 3, 4])
        self.assertEqual(fake.calls.count("compact:dry"), 3)
        self.assertEqual(fake.calls.count("compact"), 1)

    def test_pre_existing_gap_still_cleans_up_both_vouchers(self) -> None:
        # 本期原有 1、3、4（缺 2）：整理把原有的和本用例的一起前移，清理按金额认出移动后的两张。
        fake = _FakeGl(existing=(1, 3, 4))
        verdict, note = _run(fake)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(fake.nos, {1: 9.0, 2: 9.0, 3: 9.0})

    def test_failed_create_cleans_up_what_was_made(self) -> None:
        fake = _FakeGl()
        real = fake.send

        def send(env, op: str, body: dict) -> tuple[int, dict]:
            if op == "create" and fake.calls.count("create") == 2:
                fake.calls.append("create")
                return 409, {"code": "u8_rejected", "message": "U8 拒绝保存"}
            return real(env, op, body)

        fake.send = send
        verdict, _note = _run(fake)
        self.assertEqual(verdict, "FAIL")
        self.assertEqual(sorted(fake.nos), [1, 2, 3, 4])

    def test_tier2_refusal_is_na_and_builds_nothing(self) -> None:
        fake = _FakeGl(refuse=None)
        with mock.patch.object(fake, "_compact", return_value=(403, {"code": "test_account_only"})):
            verdict, _note = _run(fake)
        self.assertEqual(verdict, "N/A")
        self.assertNotIn("create", fake.calls)

    def test_u8_refusal_fails_and_cleans_up(self) -> None:
        fake = _FakeGl()
        real = fake._compact

        def compact(body: dict) -> tuple[int, dict]:
            if body.get("dry_run") or "create" not in fake.calls:
                return real(body)
            return 409, {"code": "u8_rejected", "message": "U8 拒绝凭证整理"}

        with mock.patch.object(fake, "_compact", compact):
            verdict, note = _run(fake)
        self.assertEqual(verdict, "FAIL", note)
        self.assertEqual(sorted(fake.nos), [1, 2, 3, 4])

    def test_closed_without_month_is_na(self) -> None:
        with mock.patch.object(gl_net, "run_guarded", return_value=""):
            verdict, _note = gl_net.gl_compact_closed(_ENV, CaseSpec("c", "c"), Step("custom"))
        self.assertEqual(verdict, "N/A")


class _FakeOptions:
    def __init__(self) -> None:
        self.rows = {
            "bAllowUnCheckOther": {"type": "Boolean", "value": "True", "enabled": True},
            "bAccBookFitPrint": {"type": "Boolean", "value": "False", "enabled": False},
            "IsUseMultiCurrency": {"type": "Boolean", "value": "False", "enabled": True},
        }
        self.saves: list[dict] = []

    def invoke(self, _client, route: str, fields: dict) -> tuple[int, dict]:
        if route.endswith("reports/options"):
            names = fields.get("names") or list(self.rows)
            return 200, {"ok": True, "items": [{"name": n, **self.rows[n]} for n in names if n in self.rows]}
        name, value = next(iter(fields["items"].items()))
        row = self.rows.get(name)
        if name == "IsUseMultiCurrency" or row is None or not row["enabled"]:
            return 409, {"code": "state_mismatch", "message": "不允许修改"}
        if not isinstance(value, bool):
            return 400, {"code": "bad_request", "message": "布尔型"}
        if fields.get("dry_run"):
            return 200, {"ok": True, "dry_run": True, "mode": "validate"}
        row["value"] = "True" if value else "False"
        self.saves.append(dict(fields["items"]))
        return 200, {"ok": True, "saved": 1, "items": {name: value}}


class GlOptionsReplayTests(unittest.TestCase):
    def _run(self, fake: _FakeOptions, func) -> tuple[str, str]:
        with (
            mock.patch.object(gl_net, "invoke", fake.invoke),
            mock.patch.object(gl_net, "auth_fields", return_value={"acc": "801"}),
        ):
            return func(_ENV, CaseSpec("c", "c"), Step("custom"))

    def test_flip_and_restore(self) -> None:
        fake = _FakeOptions()
        verdict, note = self._run(fake, gl_net.gl_options_flip)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(fake.saves, [{"bAllowUnCheckOther": False}, {"bAllowUnCheckOther": True}])
        self.assertEqual(fake.rows["bAllowUnCheckOther"]["value"], "True")

    def test_refusals(self) -> None:
        fake = _FakeOptions()
        verdict, note = self._run(fake, gl_net.gl_options_refused)
        self.assertEqual(verdict, "PASS", note)
        self.assertIn("bAccBookFitPrint", note)
        self.assertEqual(fake.saves, [])


if __name__ == "__main__":
    unittest.main()
