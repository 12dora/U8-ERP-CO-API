"""应收凭证原地改正（arap_voucher_inplace）的登记与 SQL 守卫测试。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import arap_voucher_inplace as avi
from co.e2e.casespec import ops_run
from co.e2e.casespec.arap_voucher_inplace_sql import (
    detail_remark_sql,
    maker_date_sql,
    manual_no_sql,
    reshape_old_0590_sql,
    sort_order_sql,
    voucher_inplace_samples,
)
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class VoucherInplaceTests(unittest.TestCase):
    def test_registered_once(self) -> None:
        names = known_names()
        cases = avi.voucher_inplace_cases()
        self.assertEqual(
            [case.name for case in cases],
            ["ar-voucher-redo-rebuild", "ar-voucher-fixed-no"],
        )
        for case in cases:
            self.assertEqual(names.count(case.name), 1, case.name)
            self.assertTrue(ops_run.has_op(case.steps[0].sql_name), case.name)

    def test_samples_pass_guard(self) -> None:
        rows = sample_sql()
        for name, query in voucher_inplace_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn("ROW:", query, name)
            self.assertIn((name, query), rows)
        pz = "AR0000000000001"
        self.assertIn("cbill", maker_date_sql(pz))
        self.assertIn("bProofSndSprt", manual_no_sql())
        self.assertIn("bMakShtSort", sort_order_sql())
        self.assertIn("GL_CodeRemark", detail_remark_sql(pz))
        reshape = reshape_old_0590_sql(pz)
        self.assertIn("INSERT INTO dbo.GL_accvouch", reshape)
        self.assertIn("ccodecontrol = NULL", reshape)
        self.assertIn("isignseq = NULL", reshape)


if __name__ == "__main__":
    unittest.main()
