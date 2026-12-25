"""发票取消制单连带弃审（arap_voucher_unaudit）的登记、SQL 形状、回放与缺数据断言。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import arap_voucher_unaudit as avu
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.arap_voucher_unaudit_sql import (
    ap_left_sql,
    ap_state_sql,
    ar_left_sql,
    ar_state_sql,
    pick_pu_invoice_sql,
    sale_head_sql,
    voucher_unaudit_samples,
)
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_AR_SPEC = CaseSpec("ar-invoice-unaudit", "s")
_AP_SPEC = CaseSpec("ap-invoice-unaudit", "s")
_STEP = Step("custom")
_PZ_AR = "AR0000000000088"
_PZ_RC = "AR0000000000089"
_PZ_AP = "AP0000000000099"
_MASTER = "C001|D01|P01|1122|1002|01|6001"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: list) -> None:
        self.answers = list(answers)
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers.pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


def _env(client: _Replay, bag: dict) -> SimpleNamespace:
    op = SimpleNamespace(acc="801", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=op, year="2026", today="2026-12-14", bag=bag)


class VoucherUnauditTests(unittest.TestCase):
    def test_registration_and_samples(self) -> None:
        names = known_names()
        cases = avu.voucher_unaudit_cases()
        self.assertEqual([c.name for c in cases], ["ar-invoice-unaudit", "ap-invoice-unaudit"])
        self.assertFalse(cases[0].optional)
        self.assertTrue(cases[1].optional)
        self.assertEqual((cases[0].steps[0].kind, cases[0].steps[0].sql_name), ("custom", "arap_ctl"))
        for case in cases:
            self.assertEqual(names.count(case.name), 1, case.name)
            for step in case.steps:
                self.assertTrue(ops_run.has_op(step.sql_name))
        samples = voucher_unaudit_samples()
        all_samples = sample_sql()
        self.assertEqual(len(samples), 6)
        for name, query in samples:
            self.assertIn((name, query), all_samples)
            self.assertEqual(sql_block_reason(query), "", name)

    def test_sql_shapes_and_guards(self) -> None:
        self.assertIn("h.SBVID = 42", sale_head_sql("42"))
        self.assertIn("coutno_id = N'AR0000000000088'", ar_state_sql("42", _PZ_AR))
        self.assertIn("SBVID = 42 AND cClue IS NOT NULL", ar_left_sql("42", _PZ_AR))
        pu_sql = pick_pu_invoice_sql()
        self.assertIn("m.cPBVCode", pu_sql)
        self.assertIn("ISNULL(m.cExchRate, 1) = 1", pu_sql)
        self.assertIn("ISNULL(b.iSum, 0) <> 0", pu_sql)
        self.assertIn("h.PBVID = 77", ap_state_sql("77", _PZ_AP))
        self.assertIn("PBVID = 77 AND cClue IS NOT NULL", ap_left_sql("77", _PZ_AP))
        with self.assertRaises(ValueError):
            ar_state_sql("42", "GL0001")
        with self.assertRaises(ValueError):
            ap_left_sql("0", _PZ_AP)

    def test_ar_fails_loudly_when_lane_data_missing(self) -> None:
        status, note = avu.ar_invoice_unaudit(_env(_Replay([]), {}), _AR_SPEC, _STEP)
        self.assertEqual(status, "FAIL")
        self.assertIn("arv_inv", note)

    def test_ar_full_flow_with_rollback_and_combined_delete(self) -> None:
        src = [{"type": "sale_invoice", "id": 501, "code": "SV001", "arap_verified": False}]
        answers = [
            {"ok": True, "id": 501},  # generate sale_invoice
            {"ok": True},  # verify
            {"ok": True},  # arap_verify
            {"ok": True, "pz_id": _PZ_AR},  # arap/voucher sale_invoice
            U8CoError(409, "state_mismatch", "已生成凭证"),  # arap_unverify 409
            {"ok": True, "id": 601},  # create ar_receipt
            {"ok": True},  # verify ar_receipt
            {"ok": True, "pz_id": _PZ_RC},  # arap/voucher ar_receipt
            U8CoError(409, "state_mismatch", "凭证不是只由销售发票生成"),  # delete rcpt with type=sale_invoice -> 409
            {"ok": True, "deleted": True},  # plain delete rcpt voucher
            {"ok": True, "cancel_no": "HXAR0000000000001"},  # writeoff
            U8CoError(409, "state_mismatch", "已核销"),  # combined delete refused -> rollback
            {"ok": True},  # cancel writeoff
            {"ok": True},  # unverify rcpt
            {"ok": True, "deleted": True},  # delete rcpt
            {"ok": True, "dry_run": True, "mode": "rollback", "detail": {"sources": src, "gl": {"sources": src}}},
            {"ok": True, "deleted": True, "pz_id": _PZ_AR, "sources": src},  # real combined delete
            {"ok": True},  # unverify sale_invoice
            {"ok": True, "deleted": True},  # delete sale_invoice
        ]
        sql_out = [
            "ROW:SV001|C001|113.00\n",  # sale_head_sql
            "ROW:3|1|1|1\n",  # ar_state_sql after writeoff 409 rollback
            "ROW:3|1|1|1\n",  # ar_state_sql after dry_run rollback
            "ROW:0\n",  # ar_left_sql after real combined delete
            "ROW:0|0|0|0\n",  # ar_state_sql after real combined delete
        ]
        client = _Replay(answers)
        bag = {"arv_inv": "10", "arv_inv_line": "11", "ar_master": _MASTER}
        with mock.patch.object(sp, "run_guarded", side_effect=sql_out):
            status, note = avu.ar_invoice_unaudit(_env(client, bag), _AR_SPEC, _STEP)
        self.assertEqual(status, "PASS", note)
        self.assertEqual(client.answers, [])
        combined_calls = [f for r, f in client.calls if r == avu._DROP and f.get("with_arap_unverify") is True]
        self.assertEqual(len(combined_calls), 3)
        self.assertTrue(combined_calls[1].get("dry_run"))
        self.assertNotIn("dry_run", combined_calls[2])

    def test_ap_marks_na_with_reason_when_no_purchase_invoice(self) -> None:
        with mock.patch.object(sp, "run_guarded", return_value=""):
            status, note = avu.ap_invoice_unaudit(_env(_Replay([]), {}), _AP_SPEC, _STEP)
        self.assertEqual(status, "N/A")
        self.assertIn("采购发票", note)

    def test_ap_full_combined_flow(self) -> None:
        src = [{"type": "purchase_invoice", "id": 701, "code": "PBV001", "arap_verified": False}]
        answers = [
            {"ok": True},  # arap_verify
            {"ok": True, "pz_id": _PZ_AP},  # arap/voucher
            U8CoError(409, "state_mismatch", "已生成凭证"),  # arap_unverify 409
            {"ok": True, "dry_run": True, "mode": "rollback", "detail": {"sources": src, "gl": {"sources": src}}},
            {"ok": True, "deleted": True, "pz_id": _PZ_AP, "sources": src},
        ]
        sql_out = [
            "ROW:701|PBV001\n",  # pick_pu_invoice_sql
            "ROW:3|1|1|1\n",  # ap_state_sql after dry_run rollback
            "ROW:0\n",  # ap_left_sql after real combined delete
            "ROW:0|0|0|0\n",  # ap_state_sql after real combined delete
        ]
        client = _Replay(answers)
        with mock.patch.object(sp, "run_guarded", side_effect=sql_out):
            status, note = avu.ap_invoice_unaudit(_env(client, {}), _AP_SPEC, _STEP)
        self.assertEqual(status, "PASS", note)
        self.assertEqual(client.answers, [])


if __name__ == "__main__":
    unittest.main()
