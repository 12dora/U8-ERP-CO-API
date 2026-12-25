"""生产订单计划字段、自定义项、子件附加字段和增删行用例（mo_fields）的登记、回读 SQL。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import mo_fields as mf
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.mo_fields_sql import mo_fields_samples, subs_left_sql
from co.e2e.casespec.picks import pick_keys
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class MoFieldsTests(unittest.TestCase):
    def test_registered_with_op(self) -> None:
        cases = mf.mo_fields_cases()
        self.assertEqual([c.name for c in cases], list(mf.NAMES))
        for spec in cases:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
            self.assertTrue(spec.optional and "bom" in spec.tags)
            self.assertLessEqual(set(spec.needs), set(pick_keys()))

    def test_bridge_change_selects_the_cases(self) -> None:
        for path in ("co/bridge/src/MoUpdateLines.cs", "co/bridge/src/MoCompExtra.cs"):
            self.assertLessEqual(set(mf.NAMES), set(select_changed([path], list(known_names()))))

    def test_readback_sql(self) -> None:
        for _name, query in mo_fields_samples():
            self.assertEqual(sql_block_reason(query), "")
        self.assertIn("IN (0)", subs_left_sql([]))
        with self.assertRaises(ValueError):
            subs_left_sql([-1])

    def test_plain_number(self) -> None:
        self.assertEqual([mf._plain("n:Qty", text) for text in ("20.000000", "2.250000", "")], ["20", "2.25", ""])


if __name__ == "__main__":
    unittest.main()
