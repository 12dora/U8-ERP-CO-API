"""幂等台账用例（casespec/idem_status）：用假桥核对判定逻辑和接线，不连服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace

from co.client.u8co_client import U8CoError
from co.e2e.casespec import idem_status, ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.dry_suite import DRY_SUITE_CLEANUP
from co.e2e.casespec.meta_batch import MB_CLEANUP, mb_cases
from co.e2e.casespec.model import Step
from co.e2e.tests import support

_MASTER = "C001|01|D01|P001|A01|1|1|13|"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class FakeBridge:
    """台账语义：带键成功写 executed；status 没有行就封存；封存的键写入前 409 key_fenced；预演带键 400。"""

    def __init__(self, fence_ignored: bool = False) -> None:
        self.rows: dict[str, dict] = {}
        self.created: list[int] = []
        self.deleted: list[int] = []
        self.fence_ignored = fence_ignored

    def call(self, route: str, fields: dict) -> dict:
        key = fields.get("idempotency_key")
        if route == idem_status.IDEM_STATUS:
            if fields.get("route") != "/u8co" + idem_status.CREATE:
                raise U8CoError(400, "bad_request", "route 必填", field="route")
            row = self.rows.setdefault(key, {"state": "fenced"})
            if row["state"] == "fenced":
                return {"ok": True, "state": "not_executed", "fenced": True}
            return {"ok": True, "state": "executed", "source": "ledger", "atomic": True, "doc_kind": "sale_order",
                    "doc_id": str(row["id"]), "doc_exists": row["id"] not in self.deleted,
                    "status": 200, "response": {"ok": True, "id": row["id"]}}
        if route == idem_status.CREATE:
            return self._create(key, fields)
        if route == idem_status.DELETE:
            self.deleted.append(fields["id"])
            return {"ok": True, "deleted": True}
        raise AssertionError(route)

    def _create(self, key: str | None, fields: dict) -> dict:
        if fields.get("dry_run") and key:
            raise U8CoError(400, "bad_request", "预演不能带 Idempotency-Key", field="idempotency_key")
        if key in self.rows and self.rows[key]["state"] == "fenced" and not self.fence_ignored:
            raise U8CoError(409, "key_fenced", "已封存")
        doc_id = 1000123 + len(self.created)
        self.created.append(doc_id)
        if key:
            self.rows[key] = {"state": "executed", "id": doc_id}
        return {"ok": True, "type": "sale_order", "id": doc_id, "code": "0000000123"}


def _env(bridge: FakeBridge) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="x")
    return SimpleNamespace(bag={"sale_master": _MASTER}, client=bridge, operator=operator, year="2026",
                           today="2026-12-08", focus="", made={}, last_code="", sql_n=0)


_STEP = Step("custom", id_from="none")


class IdemStatusCaseTests(unittest.TestCase):
    def test_executed_then_drop(self) -> None:
        bridge = FakeBridge()
        env = _env(bridge)
        verdict, note = idem_status.executed(env, None, _STEP)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(env.bag[idem_status.ST_SO_KEY], "1000123")
        verdict, note = idem_status.drop(env, None, _STEP)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(bridge.deleted, [1000123])
        self.assertNotIn(idem_status.ST_SO_KEY, env.bag)

    def test_fenced_key_is_refused_and_creates_nothing(self) -> None:
        bridge = FakeBridge()
        verdict, note = idem_status.fenced(_env(bridge), None, _STEP)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(bridge.created, [])

    def test_fence_that_does_not_hold_fails(self) -> None:
        verdict, _note = idem_status.fenced(_env(FakeBridge(fence_ignored=True)), None, _STEP)
        self.assertEqual(verdict, "FAIL")

    def test_dry_run_with_key_then_not_executed(self) -> None:
        bridge = FakeBridge()
        verdict, note = idem_status.dry(_env(bridge), None, _STEP)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(bridge.created, [])

    def test_keys_are_unique_per_run(self) -> None:
        bridge = FakeBridge()
        env = _env(bridge)
        idem_status.fenced(env, None, _STEP)
        idem_status.fenced(env, None, _STEP)
        self.assertEqual(len(bridge.rows), 2)

    def test_wired(self) -> None:
        names = known_names()
        mine = [spec.name for spec in idem_status.idem_status_cases()]
        for name in mine:
            self.assertEqual(names.count(name), 1, name)
            self.assertIn(name, [spec.name for spec in mb_cases()])
        for op in idem_status.IS_OPS:
            self.assertTrue(ops_run.has_op(op), op)
        self.assertIs(MB_CLEANUP["idempotency-status-executed"], idem_status.cleanup)
        self.assertIs(DRY_SUITE_CLEANUP["idempotency-status-executed"], idem_status.cleanup)
        for path in ("co/bridge/src/IdemMark.cs", "co/bridge/src/IdemStatus.cs", "co/bridge/src/IdemLedgerSql.cs"):
            self.assertIn("idempotency-status-fenced", select_changed([path], names))


if __name__ == "__main__":
    unittest.main()
