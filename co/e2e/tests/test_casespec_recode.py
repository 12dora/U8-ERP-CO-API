"""月底改码链路与已发货订单变更（recode）的登记、分片、SQL 形状和探针回放（已发货行变更存货）。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import recode as m
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.recode_sql import ext_col_sql, recode_samples, so_lines_sql
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.test_casespec_voucher_change import _SPEC, _STEP, _env, _Replay, _Sql

_NAMES = (
    "sale-order-change-shipped-fields",
    "sale-order-change-inv-shipped",
    "recode-chain",
    "dispatch-update-keeps-lines",
    "dispatch-change-qty-up-with-out",
)
_CHANGE = "/v1/vouchers/change"
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"
_PAIR = "ROW:C1|ST|D1|P1|I1|W1|I2\n"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _probe_client(change: object) -> _Replay:
    return _Replay({
        "/v1/vouchers/create": [{"ok": True, "id": 5}],
        "/v1/vouchers/generate": [{"ok": True, "id": 7}],
        "/v1/vouchers/verify": [{"ok": True} for _ in range(4)],
        _CHANGE: [change],
        "/v1/vouchers/delete": [{"ok": True, "deleted": True} for _ in range(2)],
    })


def _probe_sql(so_inv: str, dl_inv: str, head: str = "ROW:1|0|P1|D1\n") -> _Sql:
    return _Sql([
        ("AS v\nFROM dbo.Warehouse AS w", [_PAIR]),
        ("MIN(d.iSOsID)", ["ROW:51\n", "ROW:51\n"]),
        ("MIN(x.iDLsID)", ["ROW:61\n"]),
        ("d.foutquantity", [f"ROW:51|{so_inv}|3.0000|1.0000|3.0000|0.0000\n"]),
        ("ORDER BY x.iDLsID", [f"ROW:61|{dl_inv}|3.0000|1.0000|W1|0.0000\n"]),
        ("FROM dbo.SO_SOMain AS h", [head]),
    ])


def _probe(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.RECODE_OPS["rc_so_inv_probe"](_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops_and_routes(self) -> None:
        names = known_names()
        cases = m.recode_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        self.assertEqual(len(set(_NAMES)), len(_NAMES))
        for spec in cases:
            with self.subTest(case=spec.name):
                self.assertEqual(names.count(spec.name), 1)
                self.assertTrue(spec.requires_login)
                self.assertTrue(spec.observe)
                for route in (_CHANGE, "/v1/vouchers/generate", "/v1/vouchers/delete", "/v1/vouchers/update"):
                    self.assertIn(route, spec.routes)
                self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_pinned_to_the_seed_lane(self) -> None:
        # 私有分片表；公开树里没有。
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        for name in _NAMES:
            with self.subTest(case=name):
                self.assertIn(name, shards["lanes"]["seed"])
                self.assertIn(name, shards["pinned"]["seed"])
                others = [label for label, names in shards["lanes"].items() if label != "seed" and name in names]
                self.assertEqual(others, [])

    def test_bridge_change_selects_the_cases(self) -> None:
        picked = select_changed(["co/bridge/src/VoucherChange.cs"], list(_NAMES))
        self.assertEqual(tuple(picked), _NAMES)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in recode_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("WHERE d.ID = 7 ORDER BY d.iSOsID", so_lines_sql("7"))
        with self.assertRaises(ValueError):
            so_lines_sql("7 OR 1=1")
        with self.assertRaises(ValueError):
            ext_col_sql("SO_SOMain")


class ProbeReplayTests(unittest.TestCase):
    def test_refused_reports_u8_text_and_cleans_up(self) -> None:
        client = _probe_client(U8CoError(409, "u8_rejected", "已经生成发货单，不可以修改存货及其属性"))
        result = _probe(client, _probe_sql("I1", "I1"))
        self.assertEqual(result[0], "PASS", result)
        self.assertTrue(result[1].startswith("u8 refused: 409 u8_rejected"), result)
        sent = [fields for route, fields in client.calls if route == _CHANGE][0]
        self.assertEqual(sent["lines"], [{"op": "update", "line_id": 51, "cInvCode": "I2"}])
        self.assertEqual([route.rsplit("/", 1)[1] for route, _ in client.calls][-4:], ["verify", "delete", "verify", "delete"])

    def test_accepted_now_fails(self) -> None:
        self.assertEqual(_probe(_probe_client({"ok": True, "id": 5}), _probe_sql("I2", "I1"))[0], "FAIL")

    def test_other_refusal_or_half_changed_fails(self) -> None:
        other = _probe_client(U8CoError(409, "state_mismatch", "单据已关闭"))
        self.assertEqual(_probe(other, _probe_sql("I1", "I1"))[0], "FAIL")
        changed = _probe_client(U8CoError(409, "u8_rejected", "已经生成发货单，不可以修改存货及其属性"))
        self.assertEqual(_probe(changed, _probe_sql("I1", "I1", "ROW:1|1|P1|D1\n"))[0], "FAIL")

if __name__ == "__main__":
    unittest.main()
