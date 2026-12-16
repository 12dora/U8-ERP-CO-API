"""应付核销规则用例（arap_ap_rule）的登记、接线与 SQL 检查。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import arap_ap_rule, arap_edit_more_sql, ops_run
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("ap-writeoff-auto-rule", "ap-writeoff-rule-refuse")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class ApRuleCasesTests(unittest.TestCase):
    def test_registered_once_with_ops_tags_and_routes(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in build_cases({})}
        self.assertEqual(tuple(spec.name for spec in arap_ap_rule.arap_ap_rule_cases()), _NAMES)
        for name in _NAMES:
            self.assertEqual(names.count(name), 1, name)
            spec = cases[name]
            self.assertTrue(spec.optional, name)
            self.assertFalse(spec.exclusive, name)
            self.assertIn("acc:opt", auto_tags(spec))
            self.assertIn("period:close", auto_tags(spec))
            self.assertIn("/v1/arap/writeoff/auto", spec.routes)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name), spec.steps[0].sql_name)

    def test_read_queries_pass_sql_guard(self) -> None:
        self.assertEqual(sql_block_reason(arap_ap_rule._ap_masters_sql(2026)), "")
        self.assertEqual(sql_block_reason(arap_ap_rule._pick_multiline_pur_inv_sql("2026-09-28")), "")
        self.assertEqual(sql_block_reason(arap_ap_rule._pick_uniform_pur_inv_sql("2026-09-28")), "")
        self.assertEqual(sql_block_reason(arap_edit_more_sql.pick_uniform_sale_inv_sql("2026-09-28")), "")

    def test_restore_sql_keeps_null_distinct_from_empty(self) -> None:
        null_mark = arap_edit_more_sql.NULL_MARK
        for flag, tbl in (("AP", "Ap_Detail"), ("AR", "Ar_Detail")):
            self.assertIn(f"UPDATE {tbl} SET cDeptCode=NULL", arap_edit_more_sql.set_detail_dept_sql(flag, 1, null_mark))
            self.assertIn(f"UPDATE {tbl} SET cDeptCode=N''", arap_edit_more_sql.set_detail_dept_sql(flag, 1, ""))
            self.assertIn(f"UPDATE {tbl} SET cDeptCode=N'D01'", arap_edit_more_sql.set_detail_dept_sql(flag, 1, "D01"))
        for flag in ("AP", "AR"):
            self.assertIn("SET cValue=NULL", arap_edit_more_sql.set_acc_opt_sql(flag, "iHxRule", null_mark))
            self.assertIn("SET cValue=N''", arap_edit_more_sql.set_acc_opt_sql(flag, "iHxRule", ""))
            self.assertIn("SET cValue=N'3'", arap_edit_more_sql.set_acc_opt_sql(flag, "iHxRule", "3"))


if __name__ == "__main__":
    unittest.main()
