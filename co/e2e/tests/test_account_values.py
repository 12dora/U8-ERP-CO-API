"""账套取值（co/e2e/account_values）和挑科目规则（co/e2e/subjects）。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal

from co.e2e import account_values as av
from co.e2e import subjects
from co.e2e.casespec.arap_gen_sql import ap_master_sql, ar_master_sql
from co.e2e.casespec.bodies import sale_body
from co.e2e.casespec.env import Env
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_MASTER = "C0001|01|D01|P01|I0001|1|113||"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env(bag: dict[str, str]) -> Env:
    return Env(None, None, None, "2026-10-02", "2026", "", bag)  # type: ignore[arg-type]


class AccountValuesTests(unittest.TestCase):
    def test_read_sql_passes_the_guard(self) -> None:
        sql = av.read_sql()
        self.assertEqual(sql_block_reason(sql), "")
        self.assertIn(av.HOME_SQL, sql)
        self.assertIn(av.FOREIGN_SQL, sql)
        self.assertIn("ISNULL(f.bcal, 1) <> 0", av.FOREIGN_SQL)

    def test_parse_drops_empty_and_malformed(self) -> None:
        self.assertEqual(av.parse("港币||6.0000"), {"home_currency": "港币", "tax_rate": "6.0000"})
        self.assertEqual(av.parse("x"), {})
        self.assertEqual(av.fx_currency({}), "")
        self.assertEqual(av.literal(""), "NULL")
        self.assertEqual(av.literal("a'b"), "N'a''b'")

    def test_defaults_and_account_values(self) -> None:
        self.assertEqual(av.home_fields({}), {"cexch_name": "人民币", "iExchRate": 1, "iTaxRate": 13})
        self.assertEqual((av.other_tax_rate({}), av.rate_text({}), av.taxed({}, 15)), (9, "13", Decimal("16.95")))
        bag = {"home_currency": "港币", "tax_rate": "9.0000"}
        self.assertEqual(av.home_fields(bag), {"cexch_name": "港币", "iExchRate": 1, "iTaxRate": 9})
        self.assertEqual((av.other_tax_rate(bag), str(av.taxed(bag, 10))), (6, "10.90"))

    def test_bodies_take_the_account_values(self) -> None:
        body = sale_body(_env({"sale_master": _MASTER, "home_currency": "港币", "tax_rate": "0.0000"}))
        self.assertEqual((body["head"]["cexch_name"], body["head"]["iTaxRate"]), ("港币", 0))
        self.assertEqual(body["lines"][0]["iTaxRate"], 0)


class SubjectTests(unittest.TestCase):
    def test_usual_prefix_only_orders(self) -> None:
        role = subjects.CONTROL["AR"]
        self.assertEqual(role.filter("k"), "k.bcus = 1")
        order = role.order("k")
        self.assertTrue(order.startswith("CASE WHEN k.ccode LIKE N'1122%' THEN 0 WHEN k.ccode IN ("))
        self.assertIn("i.cNote_f = N'kzkm'", order)
        self.assertTrue(order.endswith(", k.ccode"))
        self.assertEqual(subjects.BANK.order("code"), "CASE WHEN code.ccode LIKE N'1002%' THEN 0 ELSE 1 END, code.ccode")

    def test_master_picks_filter_by_account_flags(self) -> None:
        for sql, aux in ((ar_master_sql(), "k.bcus = 1"), (ap_master_sql(), "k.bsup = 1")):
            self.assertEqual(sql_block_reason(sql), "")
            self.assertIn(aux, sql)
            self.assertNotIn("AND k.ccode LIKE", sql)


if __name__ == "__main__":
    unittest.main()
