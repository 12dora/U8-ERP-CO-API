"""红字销售发票先开票新增与修改（sale_red_invoice_edit）的登记和 SQL 形状。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import ops_run
from co.e2e.casespec import sale_red_invoice_edit as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.sale_red_invoice_edit_sql import (
    extra_rows_sql,
    must_so_set_sql,
    red_edit_sql,
    red_invoice_edit_samples,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


class RedInvoiceEditTest(unittest.TestCase):
    def test_registered(self) -> None:
        cases = {case.name: case for case in m.red_invoice_edit_cases()}
        self.assertEqual(set(cases), {"sale-red-invoice-advance", "sale-red-from-blue-edit", "sale-invoice-advance-cycle"})
        self.assertLessEqual(set(cases), set(known_names()))
        self.assertEqual([name for name, case in cases.items() if case.exclusive], ["sale-invoice-advance-cycle"])
        for case in cases.values():
            self.assertIn(case.steps[0].sql_name, ops_run._ops())
            self.assertIn("/v1/vouchers/update", case.routes)

    def test_sql_is_read_only_and_sampled(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        sampled = dict(sample_sql())
        for name, query in red_invoice_edit_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertEqual(sampled[name], query)

    def test_sql_rejects_bad_names(self) -> None:
        for cols, text in ((("chdefine0",), "E2E"), (("chdefine1",), "a'b")):
            with self.assertRaises(ValueError):
                extra_rows_sql("1", "2", text, cols)
        with self.assertRaises(ValueError):
            red_edit_sql("1 or 1=1")
        for name, new in (("bCreditSA", "TRUE"), ("bMustSO_ptxs", "1' OR 1=1")):
            with self.assertRaises(ValueError):
                must_so_set_sql(name, new, "FALSE")


if __name__ == "__main__":
    unittest.main()
