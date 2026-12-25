"""运费发票用例（pu_invoice_fee）的登记、SQL 形状和请求拼装。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec import pu_invoice_fee as fee
from co.e2e.casespec import pu_invoice_fee_sql as q
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.notes_more import _endorse_body
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_FEE = fee.Fee("I9001", "I0001", "V900001", "D901", "01")


def _run(cells: list[str], replies: list[tuple[int, dict]] | None = None) -> SimpleNamespace:
    answers = list(replies or [])
    return SimpleNamespace(
        env=SimpleNamespace(today="2026-01-18", bag={}), cells=lambda _query: cells, drops=[],
        send=lambda _route, _body: answers.pop(0), drop=lambda kind, doc: None,
    )


class Registration(unittest.TestCase):
    def test_cases_and_operations(self) -> None:
        cases = fee.pu_invoice_fee_cases()
        self.assertEqual({spec.steps[0].sql_name for spec in cases}, set(fee.PU_INVOICE_FEE_OPS))
        for spec in cases:
            self.assertIn(spec.name, known_names())
            self.assertTrue(spec.optional)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_samples_are_read_only(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        names = {name for name, _query in sample_sql()}
        for name, query in q.pu_invoice_fee_samples():
            self.assertIn(name, names)
            self.assertEqual(sql_block_reason(query), "", name)

    def test_ids_and_codes_are_checked(self) -> None:
        for bad in (lambda: q.rows_sql(0), lambda: q.first_line_sql(-1), lambda: q.other_vendor_sql("V'1")):
            with self.assertRaises(ValueError):
                bad()


class Bodies(unittest.TestCase):
    def test_request(self) -> None:
        body = fee._request(_run([]), _FEE, [{"iorisum": 10}], idiscounttaxtype=0)
        self.assertEqual(body["head"]["cPBVBillType"], "03")
        self.assertEqual(body["head"]["idiscounttaxtype"], 0)
        self.assertEqual(body["lines"], [{"cinvcode": "I9001", "itaxrate": 9, "iorisum": 10}])

    def test_rows(self) -> None:
        run = _run(["11|1|1|0|91.00|9.00|100.00|100.00"])
        self.assertEqual(fee._rows(run, 5, ("1|1|0|91.00|9.00|100.00|100.00",), "行"), [11])
        with self.assertRaises(sp._Fail):
            fee._rows(run, 5, ("1|1|0|92.00|8.00|100.00|100.00",), "行")

    def test_refuse(self) -> None:
        body = {"type": "purchase_invoice"}
        fee._refuse(_run([], [(409, {"message": "运费发票"})]), "/v1/vouchers/create", body, (409, "运费"), "拒绝")
        with self.assertRaises(sp._Fail):
            fee._refuse(_run([], [(200, {"id": 7})]), "/v1/vouchers/create", body, (409, "运费"), "拒绝")

    def test_endorse_type(self) -> None:
        line = _endorse_body("P1", ("03", "V900001", "F1", "11"), Decimal("100"))["ap_lines"][0]
        self.assertEqual((line["type"], line["id"], line["line_id"]), ("03", "F1", 11))


if __name__ == "__main__":
    unittest.main()
