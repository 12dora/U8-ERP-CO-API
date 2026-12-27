"""发货单参照多张销售订单用例（dispatch_multi_order）的登记、分片、映射和 SQL 形状。不连接服务器。"""

from __future__ import annotations

import json
import unittest

from co.e2e import shard_assign
from co.e2e.casespec import dispatch_multi_order as dm
from co.e2e.casespec import dispatch_multi_order_sql as q
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("dispatch-multi-order", "dispatch-multi-order-refuse", "dispatch-multi-order-perm")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class RegistrationTests(unittest.TestCase):
    def test_registered(self) -> None:
        self.assertEqual(tuple(one.name for one in dm.dispatch_multi_cases()), _NAMES)
        for spec in dm.dispatch_multi_cases():
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    @unittest.skipUnless(shard_assign.DEFAULT_FILE.is_file(), "没有私有 shards.json")
    def test_shards(self) -> None:
        shards = json.loads(shard_assign.DEFAULT_FILE.read_text(encoding="utf-8"))
        listed = {name for names in shards["lanes"].values() for name in names}
        self.assertLessEqual(set(_NAMES), listed)

    def test_source_files_select_the_cases(self) -> None:
        for path in ("SaleGenSoSrc.cs", "GenSourceTargets.cs"):
            picked = select_changed(["co/bridge/src/" + path], list(_NAMES))
            self.assertEqual(set(picked), set(_NAMES), path)

    def test_reached_save(self) -> None:
        row = {"source_ids": [1, 2], "message": "超过可生单数量", "trancount_before": "0"}
        self.assertTrue(dm.reached_save([row], [1, 2]))
        for bad in ({"trancount_before": ""}, {"source_ids": [2, 1]}, {"message": "单据已关闭"}):
            self.assertFalse(dm.reached_save([{**row, **bad}], [1, 2]), bad)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in q.dispatch_multi_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        for bad in (lambda: q.row_sql(0, "1"), lambda: q.other_order_sql("x'", "a", "b"),
                    lambda: q.cash_sql(1, 2), lambda: q.shipped_between_sql("1;")):
            with self.assertRaises(ValueError):
                bad()


if __name__ == "__main__":
    unittest.main()
