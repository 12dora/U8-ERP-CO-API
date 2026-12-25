"""来源单据筛选、批次档案用例（list_filters）的挑选 SQL 和登记。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from unittest import mock

from co.e2e import shard_assign
from co.e2e.casespec import list_filters
from co.e2e.casespec.list_filters import LIST_FILTER_OPS, list_filter_cases, source_pick_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class ListFilterCaseTests(unittest.TestCase):
    @unittest.skipUnless(shard_assign.DEFAULT_FILE.is_file(), "没有私有 shards.json")
    def test_registry(self) -> None:
        self.assertFalse(sql_block_reason(source_pick_sql()))
        names = [spec.name for spec in list_filter_cases()]
        self.assertEqual(names, ["list-source-filter", "archive-read-batch-property"])
        self.assertEqual({spec.steps[0].sql_name for spec in list_filter_cases()}, set(LIST_FILTER_OPS))
        shards = json.loads(shard_assign.DEFAULT_FILE.read_text(encoding="utf-8"))
        for name in names:
            self.assertIn(name, json.dumps(shards))

    def test_source_reads_start_before_the_picked_receipt(self) -> None:
        sent: list[dict] = []

        def answer(_env: object, _route: str, extra: dict) -> dict:
            sent.append(extra)
            items = [] if "changed_since" in extra else [{"id": 900}]
            return {"items": items, "watermark": "5"}

        refused = (400, {"code": "bad_request"})
        with mock.patch.object(list_filters, "_ok", answer), mock.patch.object(list_filters, "_ask", return_value=refused):
            self.assertEqual(list_filters._source_problem(None, 900, 7, "DEMO-001", "I0001"), "")
        self.assertEqual({extra["after"] for extra in sent}, {899})


if __name__ == "__main__":
    unittest.main()
