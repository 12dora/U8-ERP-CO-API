"""写入操作目录（co/bridge/res/write-operations.json）与请求向量的一致性。不连接服务器。"""

from __future__ import annotations

import importlib.util
import json
import re
import unittest
from pathlib import Path

from co.e2e.casespec.catalog import known_names
from co.e2e.tests import support

_ROOT = Path(__file__).resolve().parents[3]
_CATALOG = _ROOT / "co/bridge/res/write-operations.json"
_VECTORS = _ROOT / "co/client/tests/fixtures/write_operation_vectors.json"
_ACCESS = _ROOT / "api/u8co_api/co_access.py"
# switch：桥的这个开关为 false 时改由 SQL 写入，桥不允许用 open 开放。
_KEYS = frozenset(("id", "by", "cases", "kept", "note", "switch"))
# 按别的路由的 id 判定的写路由 → 这些 id 所在的路由。
_ALIASES = {
    "sale-orders/verify": "vouchers/verify",
    "dispatches/verify": "vouchers/verify",
    "intercompany/generate_buyer": "vouchers/generate",
}
# 复合写入没有自己的行，按各步骤判定。
_NO_ROW = frozenset(("transactions",))
# 现行配置已能打开、又不满足「U8 组件且有真实用例」的操作。只减不增：行满足规则后从这里和目录一起去掉 kept。
_KEPT = (
    "arap/voucher/delete:ar_bill+mixed",
    "arap/voucher/delete:purchase_invoice",
    "arap/voucher/delete:sale_invoice",
    "arap/voucher/delete:sale_invoice+mixed",
    "arap/writeoff/cancel:AR",
    "archives/customer_address",
    "archives/customer_address_add",
    "archives/customer_address_delete",
    "archives/customer_fields",
    "archives/customer_invoice_company",
    "archives/customer_invoice_company_add",
    "archives/customer_invoice_company_delete",
    "archives/customer_person",
    "vouchers/head_fix:dispatch",
    "vouchers/so_defines:sale_order",
    "vouchers/tax_fix:sale_invoice",
    "workflow/approve:qm_incoming_reject",
    "workflow/approve:qm_product_reject",
    "workflow/disagree:qm_incoming_reject",
    "workflow/disagree:qm_product_check",
    "workflow/disagree:qm_product_reject",
)
# 请求向量里各部分都认得、但组合起来没有对应行（因此拒绝）的 id。
_UNLISTED = frozenset((
    "arap/voucher:ap_bill+mixed",
    "arap/voucher:purchase_invoice+mixed",
    "notes/process#discount:AP",
    "vouchers/generate:dispatch<-arrival",
    "vouchers/verify#arap_verify:ar_bill",
    "vouchers/verify#verify:qm_incoming_inspect",
))


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _rows() -> list[dict]:
    return json.loads(_CATALOG.read_text(encoding="utf-8"))["operations"]


def _vectors() -> dict:
    return json.loads(_VECTORS.read_text(encoding="utf-8"))


def _route(ident: str) -> str:
    return re.split(r"[#:]", ident, maxsplit=1)[0]


def _meets_rule(row: dict) -> bool:
    return row["by"] == "u8" and bool(row["cases"])


def _openable(row: dict) -> bool:
    return _meets_rule(row) or row.get("kept") is True


def _write_routes() -> set[str]:
    spec = importlib.util.spec_from_file_location("u8co_access_table", _ACCESS)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return {action.removeprefix("co:") for action, level in module.ACCESS.items() if level == module.WRITE}


class CatalogTests(unittest.TestCase):
    def test_version_and_row_shape(self) -> None:
        self.assertEqual(json.loads(_CATALOG.read_text(encoding="utf-8"))["version"], 1)
        for row in _rows():
            self.assertLessEqual(set(row), _KEYS, row["id"])
            self.assertIn(row["by"], ("u8", "sql"), row["id"])
            self.assertIsInstance(row["cases"], list, row["id"])
            self.assertEqual(len(row["cases"]), len(set(row["cases"])), row["id"])
            self.assertIs(row.get("kept", True), True, row["id"])

    def test_ids_are_unique_and_sorted(self) -> None:
        ids = [row["id"] for row in _rows()]
        self.assertEqual(ids, sorted(set(ids)))

    def test_cases_are_registered(self) -> None:
        names = set(known_names())
        missing = {name for row in _rows() for name in row["cases"] if name not in names}
        self.assertEqual(missing, set())

    def test_every_write_route_has_rows(self) -> None:
        routes = _write_routes()
        listed = {_route(row["id"]) for row in _rows()}
        self.assertEqual(listed, routes - _NO_ROW - set(_ALIASES))
        self.assertLessEqual(set(_ALIASES.values()), listed)

    def test_kept_is_frozen(self) -> None:
        kept = [row for row in _rows() if row.get("kept")]
        self.assertEqual(tuple(row["id"] for row in kept), _KEPT)
        self.assertEqual([row["id"] for row in kept if _meets_rule(row)], [])


class VectorTests(unittest.TestCase):
    def test_legacy_rules_stay_openable(self) -> None:
        rows = {row["id"]: row for row in _rows()}
        legacy = {ident for rule in _vectors()["legacy_rules"] for ident in rule["ids"]}
        self.assertEqual([ident for ident in sorted(legacy) if ident not in rows or not _openable(rows[ident])], [])
        self.assertLessEqual(set(_KEPT), legacy)

    def test_vector_ids_are_rows_or_marked_unknown(self) -> None:
        rows = {row["id"] for row in _rows()}
        vectors = _vectors()["vectors"]
        self.assertGreaterEqual(len(vectors), 120)
        for vector in vectors:
            self.assertEqual(set(vector), {"route", "body", "ids"})
            self.assertTrue(vector["ids"], vector)
            self.assertEqual(len(vector["ids"]), len(set(vector["ids"])), vector)
        other = {ident for vector in vectors for ident in vector["ids"] if ident not in rows and "?" not in ident}
        self.assertEqual(other, _UNLISTED)

    def test_every_write_route_has_vectors(self) -> None:
        seen = {vector["route"] for vector in _vectors()["vectors"]}
        self.assertEqual(sorted(_write_routes() - seen), [])


if __name__ == "__main__":
    unittest.main()
