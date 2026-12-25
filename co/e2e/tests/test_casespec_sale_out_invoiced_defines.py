"""销售出库单已有下游销售发票时仅改表头自定义项（sale_out_invoiced_defines）的登记与 SQL 形状测试。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path

from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.ops_run import has_op
from co.e2e.casespec.sale_out_invoiced_defines_sql import (
    out_extra_cols_sql,
    out_invoice_link_sql,
    out_state_sql,
    sale_out_invoiced_defines_samples,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"
_NAMES = ("sale-out-invoiced-defines", "dry-sale-out-invoiced-defines")


class SaleOutInvoicedDefinesSpecTests(unittest.TestCase):
    def test_registered_in_catalog_ops_and_prod1(self) -> None:
        names = set(known_names())
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        prod1 = set(shards["lanes"]["prod1"])
        for case in _NAMES:
            self.assertIn(case, names)
            self.assertIn(case, prod1)
        self.assertTrue(has_op("sale_out_invoiced_defines"))
        self.assertTrue(has_op("dry_sale_out_invoiced_defines"))

    def test_sql_readonly_and_samples_registered(self) -> None:
        # 挑单 SQL 读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        sample_names = {name for name, _ in sample_sql()}
        for name, query in sale_out_invoiced_defines_samples():
            self.assertIn(name, sample_names)
            self.assertEqual(sql_block_reason(query), "")
        self.assertIn("rdrecord32_extradefine", out_extra_cols_sql())
        self.assertIn("SaleBillVouchs", out_invoice_link_sql("101", "202"))
        self.assertIn("cDefine1", out_state_sql("101", [("chdefine9", "text")]))
        with self.assertRaises(ValueError):
            out_state_sql("101", [("cdefine1", "text")])
        with self.assertRaises(ValueError):
            out_invoice_link_sql("bad", "202")


if __name__ == "__main__":
    unittest.main()
