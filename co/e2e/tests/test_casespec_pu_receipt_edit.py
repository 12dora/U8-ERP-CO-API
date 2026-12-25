"""采购入库单修改用例（pu_receipt_edit）的登记、分片、SQL 形状和外币流程回放。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e import shard_assign
from co.e2e.casespec import ops_run
from co.e2e.casespec import pu_receipt_edit as pe
from co.e2e.casespec import pu_receipt_edit_sql as q
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("purchase-in-multi-return", "purchase-in-foreign-edit", "purchase-in-multi-reject")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class RegistrationTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual(tuple(one.name for one in pe.pu_receipt_edit_cases()), _NAMES)
        for spec in pe.pu_receipt_edit_cases():
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    @unittest.skipUnless(shard_assign.DEFAULT_FILE.is_file(), "没有私有 shards.json")
    def test_shards(self) -> None:
        shards = json.loads(shard_assign.DEFAULT_FILE.read_text(encoding="utf-8"))
        for name in _NAMES:
            self.assertIn(name, shards["lanes"]["ref"])

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in q.pu_receipt_edit_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            q.receipt_lines_sql(0)


class ForeignFlowTests(unittest.TestCase):
    """外币用例的回放：桥按给出的字段改行；rate 是桥实际使用的汇率。"""

    def _run(self, rate: int) -> tuple[str, str]:
        line = {"qty": 3, "cost": 1, "tax": 0}

        def invoke(_client: object, route: str, fields: dict) -> tuple[int, dict]:
            if route.endswith("/update"):
                sent = fields["lines"][0]
                line["qty"] = sent.get("iquantity", line["qty"])
                line["cost"] = sent["iunitcost"] // 7 if "iunitcost" in sent else sent.get("ioricost", line["cost"])
                line["tax"] = sent.get("itaxrate", line["tax"])
            return 200, {"ok": True, "id": 900}

        def sql(_env: object, query: str, _label: str) -> str:
            if "foreigncurrency" in query:
                return "ROW:美元\n"
            if "decimal(18,6)" in query:
                return "ROW:1.000000\n"
            net = line["qty"] * line["cost"]
            total = net * (100 + line["tax"]) / 100
            cells = (line["qty"], line["cost"], net, total, line["cost"] * rate, net * rate, total * rate)
            return "ROW:5|0|" + "|".join(f"{cell:.2f}" for cell in cells) + "\n"

        operator = SimpleNamespace(acc="802", year="2026", code="op001", password="pw")
        env = SimpleNamespace(client=object(), operator=operator, year="2026", today="2026-10-03", bag={})
        with (
            mock.patch.object(sp, "run_guarded", sql),
            mock.patch.object(sp, "invoke", invoke),
            mock.patch.object(pe, "_seed", lambda _run: SimpleNamespace(wh="01")),
            mock.patch.object(pe, "_order", lambda *_args: (100, 200)),
        ):
            return pe.PU_RECEIPT_EDIT_OPS["pu_receipt_foreign_edit"](env, CaseSpec("s", "s"), Step("custom"))  # type: ignore[arg-type]

    def test_pass(self) -> None:
        status, detail = self._run(7)
        self.assertEqual(status, "PASS", detail)

    def test_wrong_rate_fails(self) -> None:
        self.assertEqual(self._run(1)[0], "FAIL")


if __name__ == "__main__":
    unittest.main()
