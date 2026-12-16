"""已审核单据变更（voucher_change）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec import voucher_change as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.voucher_change_sql import state_sql, voucher_change_samples
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = (
    "dispatch-change-qty-up",
    "dispatch-change-below-out",
    "sale-order-change-qty",
    "sale-order-change-below-shipped",
    "purchase-order-change-qty",
    "purchase-order-change-below-arrived",
    "arrival-change",
    "voucher-change-unverified",
)
_CHANGE = "/v1/vouchers/change"
_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_PICK = "ROW:C1|ST|D1|P1|I1|W1\n"
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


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

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})


def _so_client(change: object, verifies: int = 2) -> _Replay:
    return _Replay({
        "/v1/vouchers/create": [{"ok": True, "id": 5}],
        "/v1/vouchers/verify": [{"ok": True} for _ in range(verifies)],
        _CHANGE: [change],
        "/v1/vouchers/delete": [{"ok": True, "deleted": True}],
    })


def _run(op: str, client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.VOUCHER_CHANGE_OPS[op](_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops_and_routes(self) -> None:
        names = known_names()
        cases = m.voucher_change_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            with self.subTest(case=spec.name):
                self.assertEqual(names.count(spec.name), 1)
                self.assertTrue(spec.requires_login)
                self.assertIn(_CHANGE, spec.routes)
                self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_on_seed_lane(self) -> None:
        # 私有分片表；公开树里没有。
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        for name in _NAMES:
            lane = "prod2" if name == "arrival-change" else "seed"
            self.assertIn(name, shards["lanes"][lane])

    def test_bridge_change_selects_the_cases(self) -> None:
        picked = select_changed(["co/bridge/src/VoucherChange.cs"], list(_NAMES))
        self.assertEqual(tuple(picked), _NAMES)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in voucher_change_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("WHERE h.POID = 7", state_sql("purchase_order", "7"))
        with self.assertRaises(ValueError):
            state_sql("dispatch", "7 OR 1=1")


class ReplayTests(unittest.TestCase):
    def test_so_change_passes_and_cleans_up(self) -> None:
        client = _so_client({"ok": True, "id": 5})
        sql = _Sql([
            ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
            ("MIN(d.iSOsID)", ["ROW:51\n"]),
            ("FROM dbo.SO_SOMain AS h", ["ROW:3.0000|1|1|\n"]),
        ])
        result = _run("vc_so_qty", client, sql)
        self.assertEqual(result[0], "PASS", result)
        sent = [fields for route, fields in client.calls if route == _CHANGE][0]
        self.assertEqual(sent["lines"], [{"op": "update", "line_id": 51, "iQuantity": 3}])
        self.assertEqual([route.rsplit("/", 1)[1] for route, _ in client.calls][-2:], ["verify", "delete"])

    def test_so_change_without_changer_fails(self) -> None:
        client = _so_client({"ok": True, "id": 5})
        sql = _Sql([
            ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
            ("MIN(d.iSOsID)", ["ROW:51\n"]),
            ("FROM dbo.SO_SOMain AS h", ["ROW:3.0000|1|0|\n"]),
        ])
        self.assertEqual(_run("vc_so_qty", client, sql)[0], "FAIL")

    def test_unverified_expects_state_mismatch(self) -> None:
        client = _so_client(U8CoError(409, "state_mismatch", "单据未审核，请用修改"))
        sql = _Sql([
            ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
            ("MIN(d.iSOsID)", ["ROW:51\n"]),
            ("FROM dbo.SO_SOMain AS h", ["ROW:2.0000|0|0|\n"]),
        ])
        result = _run("vc_unverified", client, sql)
        self.assertEqual(result[0], "PASS", result)


if __name__ == "__main__":
    unittest.main()
