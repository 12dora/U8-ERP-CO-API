"""销售出库单复合修改（sale_out_joint_update）的登记、SQL 形状和小工具。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import ops_run
from co.e2e.casespec import sale_out_joint_update as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.sale_out_joint_update_sql import (
    closed_month_sql,
    out_line_sql,
    sale_out_joint_samples,
    snap_sql,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class SaleOutJointTests(unittest.TestCase):
    def test_registered_once_with_op_and_routes(self) -> None:
        (spec,) = m.sale_out_joint_cases()
        self.assertEqual(spec.name, "sale-out-joint-update")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("/v1/vouchers/update", spec.routes)
        self.assertIn("w:sale_out", spec.tags)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in sale_out_joint_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("h.ID = 7 AND b.iDLsID = 5", snap_sql("7", "5"))
        self.assertIn("CONVERT(bigint, l.ufts)", snap_sql("7", "5"))
        self.assertIn("b.ID = 7", out_line_sql("7"))
        self.assertIn("SELECT TOP (1) N'ROW:'", closed_month_sql())
        self.assertIn("m.bflag_SA", closed_month_sql("bflag_SA"))
        self.assertIn("l.dDate", snap_sql("7", "5"))
        with self.assertRaises(ValueError):
            closed_month_sql("bflag_GL; --")
        with self.assertRaises(ValueError):
            snap_sql("0", "5")

    def test_body_and_other_day(self) -> None:
        doc = m._Doc(9, 91, 7, 71)
        body = doc.body(3, 2, reverify=True)
        self.assertEqual(
            body["lines"], [{"op": "update", "line_id": 91, "iquantity": 3}]
        )
        self.assertEqual(
            body["dispatch"], {"id": 7, "lines": [{"line_id": 71, "iquantity": 2}]}
        )
        self.assertTrue(body["reverify"])
        self.assertNotIn("dispatch", doc.body(3, None))
        dated = doc.body(3, None, "2026-01-14", unverify=True)
        self.assertEqual(dated["dispatch"], {"id": 7, "ddate": "2026-01-14"})
        self.assertTrue(dated["unverify"])
        self.assertEqual(m._mid("2026|8"), "2026-08-15")
        self.assertEqual(m._other_day("2026-01-15"), "2026-01-16")
        self.assertEqual(m._other_day("2026-01-31"), "2026-01-31")


if __name__ == "__main__":
    unittest.main()
