"""采购多来源生单用例（pu_multi_source）的登记、分片、映射、SQL 形状和流程回放。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e import shard_assign
from co.e2e.casespec import ops_run
from co.e2e.casespec import pu_multi_source as pm
from co.e2e.casespec import pu_multi_source_sql as q
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("purchase-in-multi-order", "purchase-in-multi-arrival", "purchase-in-multi-check")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Checks:
    """两张检验单的最小回放：生成后各加 1、删除后还原；drift 时删除不还原。"""

    def __init__(self, pair: str = "ROW:5|6|75|76|01\n", drift: bool = False) -> None:
        self.pair, self.drift = pair, drift
        self.made = False
        self.used = 0
        self.routes: list[str] = []

    def invoke(self, _client: object, route: str, fields: dict) -> tuple[int, dict]:
        self.routes.append(route.rsplit("/", 1)[1])
        if route.endswith("/generate"):
            self.made, self.used = True, 1
            ids = [one["id"] for one in fields["sources"]]
            return 200, {"ok": True, "id": 900, "source_id": ids[0], "source_ids": ids}
        if route.endswith("/delete"):
            self.made, self.used = False, int(self.drift)
        return 200, {"ok": True}

    def sql(self, _env: object, query: str, _label: str) -> str:
        if "CROSS APPLY" in query:
            return self.pair
        if "iCheckIdBaks" in query:
            return f"ROW:{int(self.made)}|{self.used}.0000\n"
        if "b.cPOID" in query:
            return "ROW:1|1.0000|same|66\n"
        raise AssertionError("没有准备回答：" + query[:80])


def _run(client: _Checks) -> tuple[str, str]:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=object(), operator=operator, year="2026", today="2026-10-03", bag={})
    with mock.patch.object(sp, "run_guarded", client.sql), mock.patch.object(sp, "invoke", client.invoke):
        return pm.PU_MULTI_OPS["pu_multi_check"](env, CaseSpec("s", "s"), Step("custom"))  # type: ignore[arg-type]


class RegistrationTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual(tuple(one.name for one in pm.pu_multi_cases()), _NAMES)
        for spec in pm.pu_multi_cases():
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    @unittest.skipUnless(shard_assign.DEFAULT_FILE.is_file(), "没有私有 shards.json")
    def test_shards(self) -> None:
        shards = json.loads(shard_assign.DEFAULT_FILE.read_text(encoding="utf-8"))
        for name in _NAMES[:2]:
            self.assertIn(name, shards["lanes"]["ref"])
            self.assertIn(name, shards["lane_classes"]["prod"]["everywhere"])
        self.assertIn(_NAMES[2], shards["lanes"]["seed"])

    def test_source_files_select_the_cases(self) -> None:
        for path in ("StockGenInReq.cs", "PuGenSame.cs", "GenSourceTargets.cs"):
            picked = select_changed(["co/bridge/src/" + path], list(_NAMES))
            self.assertEqual(set(picked), set(_NAMES), path)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in q.pu_multi_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            q.rd_row_sql(0, 1)


class CheckFlowTests(unittest.TestCase):
    def test_pass(self) -> None:
        client = _Checks()
        status, detail = _run(client)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(client.routes, ["generate", "verify", "verify", "delete"])

    def test_not_restored_fails(self) -> None:
        status, detail = _run(_Checks(drift=True))
        self.assertEqual(status, "FAIL")
        self.assertIn("删除后检验单累计入库", detail)

    def test_no_pair_is_na(self) -> None:
        self.assertEqual(_run(_Checks(pair=""))[0], "N/A")


if __name__ == "__main__":
    unittest.main()
