"""替代 BOM、自由项、辅计量和分段损耗用例（bom_alt）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import bom_alt as ba
from co.e2e.casespec import made_inv as made
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.bom_alt_sql import bom_alt_samples, free_seed_sql, head_sql, scrap_seed_sql
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.test_casespec_made_inv import _env, _ok, _Replay, _rows, _Sql

_CREATE, _UPDATE, _VERIFY = "/v1/vouchers/create", "/v1/vouchers/update", "/v1/vouchers/verify"
_DELETE, _LOAD, _LIST = "/v1/vouchers/delete", "/v1/vouchers/load", "/v1/vouchers/list"
_ARC_C, _ARC_D = "/v1/archives/create", "/v1/archives/delete"
_PICK = ("ORDER BY ISNULL(i.bPropertyCheck, 0), i.cInvCode", ["ROW:T1|C1|C2|D1|MT1\n"])
_NAMES = ("bom-alternate", "bom-free-items", "bom-edit-aux-scrap")
_PARENT, _CHILD = "91960042", "91950042"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _state(message: str) -> U8CoError:
    return U8CoError(409, "state_mismatch", message)


def _run(op, client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(made.secrets, "randbelow", lambda _n: 42):
        return op(_env(client), CaseSpec("t", "t"), Step("custom"))


class RegistryTests(unittest.TestCase):
    def test_registered_with_ops_and_tags(self) -> None:
        cases = ba.bom_alt_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            with self.subTest(case=spec.name):
                self.assertEqual(known_names().count(spec.name), 1)
                self.assertTrue(spec.requires_login and spec.routes)
                self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
                self.assertTrue({"bom", "new:bom", "arc:inventory"} <= auto_tags(spec))

    def test_samples_pass_the_guard(self) -> None:
        names = {name for name, _query in sample_sql()}
        for name, query in bom_alt_samples():
            with self.subTest(sample=name):
                self.assertIn(name, names)
                self.assertEqual(sql_block_reason(query), "")

    def test_sql_rejects_bad_values(self) -> None:
        for bad in (lambda: head_sql("0"), lambda: scrap_seed_sql("100", 0), lambda: free_seed_sql("P'1", "A"),
                    lambda: free_seed_sql("P1", "A' OR 1=1")):
            with self.assertRaises(ValueError):
                bad()


def _alt_client() -> _Replay:
    loaded = _ok(ident_code=ba.IDENT, lines=[{"substitutes": [{}], "locators": [{}]}])
    saved = _ok(components=[{"sort_seq": 10, "base_qty_n": 2}, {"sort_seq": 20, "base_qty_n": 1}])
    return _Replay({
        _ARC_C: [_ok()],
        _CREATE: [_state("没有标准 BOM"), _ok(id=11, version=10), _ok(), _ok(id=12, bom_type=2, ident_code=ba.IDENT),
                  _state("标识已存在"), _ok(id=21, allocates=2)],
        _LOAD: [loaded],
        _LIST: [_ok(items=[{"id": 11}]), _ok(items=[{"id": 12}])],
        _UPDATE: [U8CoError(400, "bad_request", "替代 BOM 没有 version_desc"), saved, _state("已审核")],
        _VERIFY: [_ok(), _ok(), _ok(), _ok()],
        _DELETE: [_state("已审核"), _state("生产订单已引用"), _ok(), _ok(), _ok()],
        _ARC_D: [_ok()],
    })


def _alt_sql(after: str = "11|10|3|2099-12-31") -> _Sql:
    return _Sql([
        _PICK,
        ("FROM (VALUES", _rows(_PARENT)),
        ("UPDATE dbo.Inventory SET b", _rows("1")),
        ("WHERE b.BomType = 1 AND", _rows("11|10|3|2099-12-31", after)),
        ("WHERE b.BomType = 2 AND", _rows("0")),
        ("b.IdentDesc", _rows(f"2|{ba.IDENT}|{ba.MEMO}|||1|1", f"2|{ba.IDENT}|{ba.MEMO}改|||1|2")),
        ("UNION ALL SELECT 'C'", [f"ROW:P|0|{_PARENT}|\nROW:C|10|C1|\nROW:C|20|C2|\n"]),
        ("FROM dbo.mom_orderdetail AS d WHERE", _rows("2|12")),
        ("(SELECT COUNT(*) FROM dbo.bom_bom AS x", _rows("0")),
        ("DELETE FROM dbo.CurrentStock", _rows("0")),
    ])


class AlternateTests(unittest.TestCase):
    def test_cycle(self) -> None:
        client = _alt_client()
        status, detail = _run(ba.bom_alternate, client, _alt_sql())
        self.assertEqual(status, "PASS", detail)
        self.assertIn("生产订单已引用", detail)
        created = client.bodies(_CREATE)
        self.assertTrue(created[2]["dry_run"])
        self.assertEqual(created[3]["head"], {"inv_code": _PARENT, "bom_type": 2, "ident_code": ba.IDENT, "ident_desc": ba.MEMO})
        self.assertEqual(created[5]["lines"][0]["bom_ident"], ba.IDENT)
        self.assertEqual([body["filter"] for body in client.bodies(_LIST)], [{"code": _PARENT}, {"code": _PARENT, "bom_type": 2}])
        self.assertEqual([body["id"] for body in client.bodies(_DELETE)], [12, 12, 21, 12, 11])
        self.assertEqual([(body["id"], body["action"]) for body in client.bodies(_VERIFY)],
                         [(11, "verify"), (12, "verify"), (12, "unverify"), (11, "unverify")])

    def test_changed_standard_version_fails(self) -> None:
        status, detail = _run(ba.bom_alternate, _alt_client(), _alt_sql("11|10|3|2026-10-01"))
        self.assertEqual(status, "FAIL")
        self.assertIn("标准 BOM 的状态和失效日期", detail)


class FreeItemTests(unittest.TestCase):
    def _sql(self, after: list[str]) -> _Sql:
        want = [f"P|0|{_PARENT}|A", f"C|10|{_CHILD}|A", f"C|20|{_CHILD}|B", "C|30|C2|", f"S|30|{_CHILD}|A", f"S|30|{_CHILD}|B"]
        moved = [want[0], want[1], *want[3:], f"C|40|{_CHILD}|B"]
        blocks = ["".join(_rows(*rows)) for rows in (want, after or want, moved)]
        return _Sql([
            _PICK,
            ("FROM (VALUES", _rows(_PARENT, _CHILD)),
            ("UPDATE dbo.Inventory SET b", _rows("1", "1")),
            ("INSERT INTO dbo.bas_part", _rows("1", "1", "1")),
            ("UNION ALL SELECT 'C'", blocks),
            ("(SELECT COUNT(*) FROM dbo.bom_bom AS x", _rows("0")),
            ("DELETE FROM dbo.bas_part", _rows("1", "2")),
            ("DELETE FROM dbo.CurrentStock", _rows("0", "0")),
        ])

    def _client(self) -> _Replay:
        loaded = _ok(lines=[{"free1": "A"}, {"free1": "B"}, {}])
        return _Replay({_ARC_C: [_ok(), _ok()], _CREATE: [_ok(id=11)], _LOAD: [loaded], _UPDATE: [_ok(), _ok()],
                        _DELETE: [_ok()], _ARC_D: [_ok(), _ok()]})

    def test_cycle(self) -> None:
        client, sql = self._client(), self._sql([])
        status, detail = _run(ba.bom_free_items, client, sql)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([line.get("free1") for line in client.bodies(_CREATE)[0]["lines"]], ["A", "B", None])
        self.assertIn("bConfigFree1 = 1", next(text for text in sql.seen if "UPDATE dbo.Inventory SET b" in text))

    def test_lost_free_item_fails_and_cleans_up(self) -> None:
        client, sql = self._client(), self._sql([f"P|0|{_PARENT}|"])
        status, detail = _run(ba.bom_free_items, client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("改备注、用量后的物料", detail)
        self.assertEqual([body["id"] for body in client.bodies(_DELETE)], [11])
        self.assertEqual(sum("DELETE FROM dbo.bas_part" in text for text in sql.seen), 2)


if __name__ == "__main__":
    unittest.main()
