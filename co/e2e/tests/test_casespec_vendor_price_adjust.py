"""供应商存货调价单用例：登记、回读语句只读、一轮新增 → 审核 → 弃审 → 再审核的回放。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import vendor_price_adjust as case
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.vendor_price_adjust_sql import vendor_price_adjust_samples
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


class _Bridge:
    """只有一张单、一行价格的假桥。duplicate=True 模拟再审核重复插入。"""

    def __init__(self, duplicate: bool = False) -> None:
        self.env = SimpleNamespace(today="2026-01-05")
        self.undo: list[tuple[str, dict, str]] = []
        self.prices: dict[int, int] = {}
        self.duplicate = duplicate
        self.ops: dict[int, int] = {}

    def pick(self, query: str, _count: int) -> list[str]:
        return ["S900001", "D901", "01", "W01", "I900001", "I900002"] if "Ven_Inv_Price" not in query else ["11.3", "10", "-"]

    def cell(self, query: str) -> str:
        if "COUNT(*)" in query:
            return "2" if self.duplicate else "1"
        return "x" if self.prices else ""

    def made(self, _route: str, extra: dict, _what: str) -> int:
        doc = len(self.ops) + 1
        self.ops[doc] = extra["lines"][0].get("operationtype", 0)
        return doc

    def drop(self, kind: str, doc: int) -> None:
        self.undo.append(("delete", {"id": doc}, kind))

    unverify = drop

    def send(self, _route: str, body: dict) -> tuple[int, dict]:
        if body.get("action") == "verify" and self.prices and not body.get("overwrite"):
            return 409, {"code": "u8_rejected", "detail": {"reason": "price_exists"}}
        return 200, {}

    def ok(self, _route: str, extra: dict, _what: str) -> dict:
        if extra["action"] == "unverify":
            return {"prices_kept": True}
        if self.ops[extra["id"]] == 2:
            self.prices.clear()
            return {"prices": [{"effect": "deleted", "price_id": 7}]}
        effect = "updated" if self.prices else "added"
        self.prices[7] = 1
        return {"prices": [{"effect": effect, "price_id": 7}]}


class VendorPriceAdjustTests(unittest.TestCase):
    def test_registered(self) -> None:
        names = [one.name for one in case.vendor_price_adjust_cases()]
        self.assertEqual(names, ["vendor-price-adjust-cycle", "vendor-price-adjust-reverify"])
        self.assertTrue(set(names) <= set(known_names()))

    def test_queries_are_read_only(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        for name, query in vendor_price_adjust_samples():
            self.assertIn(sql_block_reason(query), (None, ""), name)

    def test_reverify_passes(self) -> None:
        self.assertEqual(case._again_body(_Bridge())[0], "PASS")

    def test_reverify_catches_duplicate(self) -> None:
        with self.assertRaises(Exception) as caught:
            case._again_body(_Bridge(duplicate=True))
        self.assertIn("重复", str(caught.exception))

    def test_missing_seed_is_na(self) -> None:
        with mock.patch.object(_Bridge, "pick", return_value=None):
            self.assertEqual(case._cycle_body(_Bridge())[0], "N/A")


if __name__ == "__main__":
    unittest.main()
