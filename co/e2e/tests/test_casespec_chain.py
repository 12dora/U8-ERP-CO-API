"""整条业务链用例（chain_sale、chain_purchase）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import copy
import unittest

from co.e2e.casespec import chain_purchase as cp
from co.e2e.casespec import chain_sale as cs
from co.e2e.casespec import chain_sql as cq
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.chain_fake import PU_COLS, STALE, STALE_RED, FakeU8, run_case, undone_in_reverse

_SALE = ("chain-sale-domestic", "chain-sale-foreign", "chain-sale-foreign-taxed", "chain-sale-return")
_PURCHASE = ("chain-purchase-pay", "chain-buy-sell", "chain-purchase-return")
_READY = "0|1|1|1|0|0"
_PARTS = "C900001|01|D901|P900001|I0001|W01"
_SEED = "W01|S900001|D901|I0001|01"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _ledger(docs: int, amount: object, home: object | None = None) -> dict[str, object]:
    return {"ledger.docs": docs, "ledger.balance": amount if home is None else home, "ledger.balance_fc": amount}


def _open(name: str, amount: object, home: object | None = None) -> dict[str, object]:
    return {f"{name}_open.fc": amount, f"{name}_open.home": amount if home is None else home}


def _sale_effects(total: object = 200, home: object | None = None) -> dict[str, dict[str, object]]:
    nat = total if home is None else home
    return {
        "create sale_order#1": {"so.qty": 2},
        "verify sale_order#1": {"so.audited": 1},
        "create dispatch#1": {"dl.qty": 2, "so.shipped": 2},
        "verify dispatch#1": {"dl.audited": 1},
        "create sale_out#1": {"out.qty": 2, "dl.out": 2},
        "verify sale_out#1": {"out.audited": 1, "stock.qty": -2},
        "create sale_invoice#1": {"inv.qty": 2, "inv.total": total, "inv.home": nat, "so.invoiced": 2, "dl.invoiced": 2, "out.invoiced": 2},
        "verify sale_invoice#1": {"inv.audited": 1},
        "arap_verify sale_invoice#1": {"inv.ar_audited": 1, **_ledger(1, total, nat), **_open("inv", total, nat)},
    }


def _fund_effects(kind: str, amount: object, home: object, bills: tuple[str, ...]) -> dict[str, dict[str, object]]:
    paid: dict[str, object] = {"ledger.procs": 2, "fund.open_fc": f"-{amount}"}
    return {
        f"create {kind}#1": {"ledger.closes": 1, "fund.open_fc": amount},
        f"verify {kind}#1": {"fund.audited": 1, **_ledger(1, f"-{amount}", f"-{home}")},
        "writeoff#1": {**paid, **{key: value for name in bills for key, value in _open(name, f"-{amount}", f"-{home}").items()}},
    }


def _sale_answers(ready: str = _READY) -> list[tuple[str, object]]:
    return [
        ("cYjzzsCode", ready), ("cCusRegCode", "26"), ("AS ss", "1002|1"), ("fitemss98", "01"),
        ("JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock", _PARTS),
        ("MIN(d.iSOsID)", "11"), ("MIN(x.iDLsID)", ["21", "22"]), ("ORDER BY b.AutoID", ["41|26", "42|26"]),
        ("MAX(LTRIM(RTRIM(d.cCode)))", "1122"), ("h.cSBVCode", ["26|FP1", "26|FP2"]), ("h.cVouchID", ["48|SK1"]),
        ("COUNT(DISTINCT CONVERT(varchar(4), g.iperiod)", "3|1|200|200|0|1|200|0"),
        ("cPZid = N'", "0"), (" = 10", "0|0"),
    ]


def _domestic() -> FakeU8:
    effects = {**_sale_effects(), **_fund_effects("ar_receipt", 200, 200, ("inv",)),
               "voucher sale_invoice#1": {"ledger.vouchered": 1, "ledger.gl_rows": 1}}
    return FakeU8(effects, _sale_answers())


def _foreign() -> FakeU8:
    fx = "5|C900002|外币|7.10000000|112202|6601|6602|D902|P900002"
    effects = {
        **_sale_effects(950, 6745), **_fund_effects("ar_receipt", 2000, 14200, ()),
        "create ar_bill#1": {"ledger.bills": 1},
        "verify ar_bill#1": {**_ledger(1, 1050, 7455), **_open("bill", 1050, 7455)},
        "voucher sale_invoice#1": {"ledger.vouchered": 2, "ledger.gl_rows": 2},
    }
    effects["writeoff#1"].update({**_open("inv", -950, -6745), **_open("bill", -1050, -7455)})
    answers = _sale_answers()
    fixed = [("ORDER BY h.SBVID DESC", fx), ("dbo.Ap_Vouch AS h WHERE h.Auto_ID", "R0|YS1"),
             ("COUNT(DISTINCT CONVERT(varchar(4), g.iperiod)", "5|1|14200|14200|0|2|14200|2000")]
    return FakeU8(effects, fixed + answers)


def _sale_return() -> FakeU8:
    effects = {
        **_sale_effects(),
        "create sale_return#1": {"ret.qty": -1, "so.shipped": -1, "so.returned": 1, "dl.returned": 1, "dl.returned_billed": 1},
        "verify sale_return#1": {"ret.audited": 1},
        "create sale_out#2": {"red_out.qty": -1, "ret.out": -1},
        "verify sale_out#2": {"red_out.audited": 1, "stock.qty": 1},
        "create sale_invoice#2": {"red.qty": -1, "red.total": -100, "red.home": -100, "so.invoiced": -1, "ret.invoiced": -1, "red_out.invoiced": -1},
        "verify sale_invoice#2": {"red.audited": 1},
        "arap_verify sale_invoice#2": {"red.ar_audited": 1, **_ledger(1, -100), **_open("red", -100)},
        "offset#1": {"ledger.procs": 2, **_open("red", 100), **_open("inv", -100)},
    }
    return FakeU8(effects, _sale_answers())


def _buy_effects(arrival: bool) -> dict[str, dict[str, object]]:
    effects: dict[str, dict[str, object]] = {
        "create purchase_order#1": {"po.qty": 2},
        "verify purchase_order#1": {"po.audited": 1},
        "create purchase_in#1": {"rd.qty": 2, "po.received": 2},
        "verify purchase_in#1": {"rd.audited": 1, "stock.qty": 2},
        "create purchase_invoice#1": {"bill.qty": 2, "bill.total": "2.26", "bill.home": "2.26", "rd.invoiced": 2, "po.invoiced": 2},
        "verify purchase_invoice#1": {"bill.audited": 1},
        "arap_verify purchase_invoice#1": {"bill.ap_audited": 1, **_ledger(1, "2.26"), **_open("bill", "2.26")},
        "voucher purchase_invoice#1": {"ledger.vouchered": 1, "ledger.gl_rows": 1},
    }
    if arrival:
        effects["create arrival#1"] = {"arr.qty": 2, "po.arrived": 2}
        effects["verify arrival#1"] = {"arr.audited": 1}
        effects["create purchase_in#1"]["arr.stocked"] = 2
    return effects


def _buy_answers(arrival: str = "1") -> list[tuple[str, object]]:
    return [
        ("cYjzzsCode", _READY), ("cPuTaxCode", _READY), ("cCusRegCode", "26"), ("AS ss", "1002|1"), ("fitemss98", "01"),
        ("iBillType", arrival), ("GL_mend", "0"), ("bPTHavePO", "1"),
        ("t.cCusCode", _SEED + "|C900001|01|D902|P900001"), ("pt.cPTCode", _SEED),
        ("MIN(d.ID)", "11"), ("MIN(s.Autoid)", ["12", "13"]), ("MIN(b.AutoID)", ["14", "15"]), ("MIN(b.ID)", ["16", "17"]),
        ("MIN(d.iSOsID)", "21"), ("MIN(x.iDLsID)", "22"), ("ORDER BY b.AutoID", "41|26"),
        ("MAX(LTRIM(RTRIM(d.cCode)))", "2202"), ("h.cPBVCode", ["01|CG1", "01|CG2"]), ("h.cVouchID", "49|FK1"),
        ("COUNT(DISTINCT CONVERT(varchar(4), g.iperiod)", ["3|1|2.26|2.26|0|1|2.26|0", "2|1|2.26|2.26|0|1|-2.26|0"]),
        ("cPZid = N'", "0"), (" = 10", "0|0"),
    ]


def _purchase_pay(arrival: bool = True) -> FakeU8:
    effects = {
        **_buy_effects(arrival), **_fund_effects("ap_payment", "2.26", "2.26", ("bill",)),
        "create purchase_settle#1": {"rd.settled": 2, "bill.settled": 2, "bill.dated": 1},
        "voucher ap_payment#1": {"ledger.vouchered": 1, "ledger.gl_rows": 1, "fund.vouchered": 1},
    }
    return FakeU8(effects, _buy_answers("1" if arrival else "0"), PU_COLS)


def _buy_sell() -> FakeU8:
    effects = {**_buy_effects(False), **_sale_effects()}
    return FakeU8(effects, _buy_answers(), PU_COLS)


def _purchase_return() -> FakeU8:
    effects = {
        **_buy_effects(True),
        "create purchase_return#1": {"ret.qty": -1, "arr.returned": 1, "po.returned": 1, "po.arrived": -1},
        "verify purchase_return#1": {"ret.audited": 1},
        "create purchase_in#2": {"red_rd.qty": -1, "ret.stocked": -1, "po.received": -1},
        "verify purchase_in#2": {"red_rd.audited": 1, "stock.qty": -1},
        "create purchase_invoice#2": {"red.qty": -1, "red.total": "-1.13", "red.home": "-1.13", "red_rd.invoiced": -1, "po.invoiced": -1},
        "verify purchase_invoice#2": {"red.audited": 1},
        "arap_verify purchase_invoice#2": {"red.ap_audited": 1, **_ledger(1, "-1.13"), **_open("red", "-1.13")},
        "offset#1": {"ledger.procs": 2, **_open("red", "1.13"), **_open("bill", "-1.13")},
    }
    return FakeU8(effects, _buy_answers(), PU_COLS)


_RUNS = {
    "chain-sale-domestic": (cs.CHAIN_SALE_OPS["chain_sale_domestic"], _domestic),
    "chain-sale-foreign": (cs.CHAIN_SALE_OPS["chain_sale_foreign"], _foreign),
    "chain-sale-foreign-taxed": (cs.CHAIN_SALE_OPS["chain_sale_foreign_taxed"], _foreign),
    "chain-sale-return": (cs.CHAIN_SALE_OPS["chain_sale_return"], _sale_return),
    "chain-purchase-pay": (cp.CHAIN_PURCHASE_OPS["chain_purchase_pay"], _purchase_pay),
    "chain-buy-sell": (cp.CHAIN_PURCHASE_OPS["chain_buy_sell"], _buy_sell),
    "chain-purchase-return": (cp.CHAIN_PURCHASE_OPS["chain_purchase_return"], _purchase_return),
}


class RegistryTests(unittest.TestCase):
    def test_registered_with_ops_tags_and_coverage(self) -> None:
        names = known_names()
        specs = cs.chain_sale_cases() + cp.chain_purchase_cases()
        self.assertEqual(tuple(spec.name for spec in specs), _SALE + _PURCHASE)
        for spec in specs:
            with self.subTest(case=spec.name):
                self.assertEqual(names.count(spec.name), 1)
                self.assertTrue(spec.optional and spec.requires_login)
                self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
                chain = {"chain:sale"} if spec.name in _SALE else {"chain:pu"}
                self.assertTrue(chain | {"stock", "period:close"} <= auto_tags(spec))
        self.assertIn("chain-sale-domestic", select_changed(["co/bridge/src/SaleEdit.cs"], list(names)))
        self.assertIn("chain-purchase-pay", select_changed(["co/bridge/src/PuInv.cs"], list(names)))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in cq.chain_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)

    def test_sql_refuses_bad_values(self) -> None:
        for bad in (lambda: cq.ready_sql("AR", "2026"), lambda: cq.ready_sql("GL", "2026-12-24"), lambda: cq.so_watch("1;--"),
                    lambda: cq.voucher_sql("AR", "GL1", "C", ()), lambda: cq.fund_sql("AR", "26")):
            with self.assertRaises(ValueError):
                bad()
        self.assertIn("N'O''1'", cq.ledger_watch("AR", "O'1").query)

    def test_payable_balance_is_credit_minus_debit(self) -> None:
        doc = cq.DocNo("01", "CG1")
        self.assertIn("ISNULL(d.iCAmount_f, 0) - ISNULL(d.iDAmount_f, 0)", cq.open_watch("bill_open", "AP", doc).query)
        self.assertIn("-SUM(CASE WHEN g.csup_id = N'S900001'", cq.voucher_sql("AP", "AP1", "S900001", (doc,)))


class ReplayTests(unittest.TestCase):
    def test_every_chain_goes_forward_and_back_on_the_same_documents(self) -> None:
        for name, (op, build) in _RUNS.items():
            with self.subTest(case=name):
                fake = build()
                status, detail = run_case(op, fake)
                self.assertEqual(status, "PASS", detail)
                self.assertTrue(undone_in_reverse(fake.calls), fake.calls)
                self.assertEqual({key: value for key, value in fake.cells.items() if value}, {})

    def test_purchase_without_arrivals_receives_from_the_order(self) -> None:
        fake = _purchase_pay(arrival=False)
        status, detail = run_case(_RUNS["chain-purchase-pay"][0], fake)
        self.assertEqual(status, "PASS", detail)
        self.assertNotIn("create arrival#1", fake.calls)

    def test_payment_voucher_is_really_made_and_deleted(self) -> None:
        fake = _purchase_pay()
        run_case(_RUNS["chain-purchase-pay"][0], fake)
        made = [body for route, body in fake.bodies if route == "/v1/arap/voucher"]
        self.assertEqual([body["type"] for body in made], ["purchase_invoice", "ap_payment"])
        self.assertNotIn("dry_run", made[1])
        dropped = [body.get("type") for route, body in fake.bodies if route == "/v1/arap/voucher/delete"]
        self.assertEqual(dropped, [None, "purchase_invoice"])

    def test_foreign_bodies(self) -> None:
        for name, tax in (("chain-sale-foreign", 0), ("chain-sale-foreign-taxed", 13)):
            fake = _foreign()
            run_case(_RUNS[name][0], fake)
            sent = {body["type"]: body for route, body in fake.bodies if route in ("/v1/vouchers/create", "/v1/vouchers/generate")}
            order = sent["sale_order"]
            self.assertEqual((order["head"]["cexch_name"], order["head"]["iTaxRate"], order["lines"][0]["iTaxRate"]), ("外币", tax, tax))
            invoice = sent["sale_invoice"]
            self.assertEqual((invoice["head"]["cvouchtype"], invoice["lines"][0]["isum"]), ("27" if tax == 0 else "26", 950.0))
            self.assertEqual(sent["ar_receipt"]["lines"][0]["iAmt_f"], 2000.0)
            wrote = next(body for route, body in fake.bodies if route == "/v1/arap/writeoff")
            self.assertEqual([(item["type"], item["amount"]) for item in wrote["items"]], [("sale_invoice", 950.0), ("ar_bill", 1050.0)])


class RefusalTests(unittest.TestCase):
    def test_missing_preconditions_stop_before_the_first_write(self) -> None:
        for ready, needle in (("1|1|1|1|0|0", "已结账"), ("0|0|1|1|0|0", "受控"), ("0|1|0|1|0|0", "收入科目"), ("0|1|1|0|0|0", "税金科目"),
                              ("0|1|1|1|2|0", "未审核的收款单"), ("0|1|1|1|0|8", "核销规则")):
            fake = FakeU8({}, _sale_answers(ready))
            status, detail = run_case(_RUNS["chain-sale-domestic"][0], fake)
            self.assertEqual((status, fake.calls), ("N/A", []), detail)
            self.assertIn(needle, detail)

    def test_no_sample_is_not_applicable(self) -> None:
        for name, part in (("chain-sale-return", "JOIN dbo.Inventory AS i ON EXISTS"), ("chain-sale-foreign", "ORDER BY h.SBVID DESC"),
                           ("chain-buy-sell", "t.cCusCode"), ("chain-purchase-return", "pt.cPTCode")):
            op, build = _RUNS[name]
            fake = build()
            fake.answers.insert(0, (part, ""))
            status, detail = run_case(op, fake)
            self.assertEqual((status, fake.calls), ("N/A", []), f"{name}：{detail}")

    def test_wrong_backwrite_fails_and_cleans_up(self) -> None:
        for key, cell in (("create dispatch#1", "so.shipped"), ("verify sale_out#1", "stock.qty"), ("voucher sale_invoice#1", "ledger.vouchered")):
            fake = _domestic()
            fake.effects = copy.deepcopy(fake.effects)
            fake.effects[key][cell] = 7
            status, detail = run_case(_RUNS["chain-sale-domestic"][0], fake)
            self.assertEqual(status, "FAIL")
            self.assertIn(cell, detail)
            self.assertTrue(undone_in_reverse(fake.calls), fake.calls)

    def test_voucher_with_other_amount_fails(self) -> None:
        fake = _domestic()
        fake.answers.insert(0, ("COUNT(DISTINCT CONVERT(varchar(4), g.iperiod)", "3|1|200|200|0|1|100|0"))
        status, detail = run_case(_RUNS["chain-sale-domestic"][0], fake)
        self.assertEqual(status, "FAIL")
        self.assertIn("往来净额", detail)

    def test_blue_invoice_left_by_u8_is_reported(self) -> None:
        fake = _domestic()
        fake.refuse["create sale_invoice#1"] = STALE
        status, detail = run_case(_RUNS["chain-sale-domestic"][0], fake)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("留给快照还原", detail)
        self.assertEqual(fake.calls[-1], "undo verify sale_invoice#1")

    def test_red_invoice_must_be_deletable(self) -> None:
        fake = _sale_return()
        fake.refuse["create sale_invoice#2"] = STALE_RED
        self.assertEqual(run_case(_RUNS["chain-sale-return"][0], fake)[0], "FAIL")

    def test_leftover_document_fails(self) -> None:
        fake = _domestic()
        fake.answers.insert(0, ("(SELECT COUNT(*) FROM dbo.SO_SOMain WHERE ID = 10", "1|1"))
        status, detail = run_case(_RUNS["chain-sale-domestic"][0], fake)
        self.assertEqual(status, "FAIL")
        self.assertIn("残留", detail)


if __name__ == "__main__":
    unittest.main()
