"""只读例外用例（readonly_exception）的登记与判定。替身桥按只读名单和调用系统回应，不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace

from co.client.u8co_client import U8CoError
from co.e2e import testdata
from co.e2e.casespec import ops_run
from co.e2e.casespec import readonly_exception as rox
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.tests import support

_SPEC = CaseSpec("rox-x", "t")
_STEP = Step("custom")
_NAMES = tuple("read-only-exception-" + name for name in ("config", "purchase", "inventory", "closed", "read"))
_OPEN = {(probe.what, probe.route) for probe in rox.PURCHASE + rox.INVENTORY}


def _rows() -> list[dict]:
    rows = []
    for type_, op, kind in rox.RULES:
        row: dict = {"accounts": ["803"], "callers": ["app-a"], "type": type_, "op": op}
        row.update({"archives": [kind]} if type_ == "archives" else {"voucher": kind})
        rows.append(row)
    return rows


class FakeBridge:
    """803 只读：只有调用系统 app-a 发 _OPEN 里的写入才越过闸门（回 after），其余写入 403。"""

    def __init__(self, after: tuple[int, str] = (404, "not_found"), callers: tuple = ("app-a",)) -> None:
        self.after = after
        self.callers = callers
        self.read_only = ["803"]
        self.rows = _rows()
        self.open = _OPEN
        self.calls: list[tuple[str, dict]] = []

    def health(self) -> dict:
        return {"ok": True, "read_only_accounts": self.read_only, "read_only_exceptions": self.rows}

    def _is_open(self, route: str, fields: dict) -> bool:
        for probe in rox.PURCHASE + rox.INVENTORY + rox.CLOSED:
            if probe.route == route and all(fields.get(key) == value for key, value in probe.body.items()):
                return (probe.what, probe.route) in self.open
        return False

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        if route == rox.CLOSE_STATUS:
            return {"ok": True, "items": []}
        if fields.get("caller_trust") in self.callers and self._is_open(route, fields):
            raise U8CoError(self.after[0], self.after[1], "业务拒绝")
        raise U8CoError(403, "account_read_only", "该账套只开放读取")


def _env(bridge: FakeBridge, acc: str = "801") -> SimpleNamespace:
    operator = SimpleNamespace(acc=acc, year="2026", code="op001", password="pw")
    return SimpleNamespace(client=bridge, operator=operator, year="2026", today="2026-10-03", bag={})


def _run(op: str, bridge: FakeBridge, acc: str = "801") -> tuple[str, str]:
    return rox.READONLY_EXCEPTION_OPS[op](_env(bridge, acc), _SPEC, _STEP)


class ReadOnlyExceptionTests(unittest.TestCase):
    def setUp(self) -> None:
        support.install()
        testdata.use(support.sample_testdata())

    def tearDown(self) -> None:
        support.reset()

    def test_registered_once(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in build_cases({})}
        for name in _NAMES:
            with self.subTest(name=name):
                self.assertEqual(names.count(name), 1)
                self.assertTrue(cases[name].routes)
                self.assertTrue(all(ops_run.has_op(step.sql_name) for step in cases[name].steps))

    def test_all_pass_on_the_configured_account(self) -> None:
        bridge = FakeBridge()
        for op in rox.READONLY_EXCEPTION_OPS:
            with self.subTest(op=op):
                status, detail = _run(op, bridge)
                self.assertEqual(status, "PASS", detail)
        self.assertTrue(all(fields["acc"] == "803" for _route, fields in bridge.calls))
        writes = [fields for route, fields in bridge.calls if route != rox.CLOSE_STATUS]
        self.assertTrue(all(fields["dry_run"] is True for fields in writes))

    def test_not_configured_is_na_without_calls(self) -> None:
        testdata.use({})
        bridge = FakeBridge()
        for op in rox.READONLY_EXCEPTION_OPS:
            self.assertEqual(_run(op, bridge)[0], "N/A")
        self.assertEqual(bridge.calls, [])

    def test_unsafe_account_fails_without_calls(self) -> None:
        writable = FakeBridge()
        writable.read_only = []
        self.assertEqual(_run("rox_purchase", writable)[0], "FAIL")
        own = FakeBridge()
        self.assertEqual(_run("rox_purchase", own, "803")[0], "FAIL")
        denied = FakeBridge()
        acc = support.foreign_account()
        denied.read_only = [acc]
        data = support.sample_testdata()
        data["readonly_exceptions"]["account"] = acc
        testdata.use(data)
        self.assertEqual(_run("rox_purchase", denied)[0], "FAIL")
        self.assertEqual(writable.calls + own.calls + denied.calls, [])

    def test_exception_not_open_or_open_to_everyone_fails(self) -> None:
        self.assertEqual(_run("rox_purchase", FakeBridge(callers=()))[0], "FAIL")
        self.assertEqual(_run("rox_purchase", FakeBridge(callers=("app-a", None)))[0], "FAIL")
        self.assertEqual(_run("rox_inventory", FakeBridge(callers=("app-a", "e2e-other")))[0], "FAIL")

    def test_login_permission_and_server_errors_do_not_prove_admission(self) -> None:
        for after in ((401, "login_failed"), (403, "forbidden"), (504, "outcome_unknown")):
            with self.subTest(after=after):
                self.assertEqual(_run("rox_purchase", FakeBridge(after=after))[0], "FAIL")

    def test_wider_configuration_fails_closed_case(self) -> None:
        bridge = FakeBridge()
        bridge.open = _OPEN | {(probe.what, probe.route) for probe in rox.CLOSED[-1:]}
        status, detail = _run("rox_closed", bridge)
        self.assertEqual(status, "FAIL")
        self.assertIn("客户新增", detail)

    def test_missing_rule_is_named(self) -> None:
        bridge = FakeBridge()
        bridge.rows = bridge.rows[:-1]
        status, detail = _run("rox_config", bridge)
        self.assertEqual(status, "FAIL")
        self.assertIn("archives/create/inventory", detail)


if __name__ == "__main__":
    unittest.main()
