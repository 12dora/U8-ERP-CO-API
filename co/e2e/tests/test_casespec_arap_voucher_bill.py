"""外币发票 + 应收单合并制单（arap_voucher_bill）的登记、正文、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import arap_voucher_bill as avb
from co.e2e.casespec import arap_voucher_bill_sql as q
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.compose_registry import COMPOSE_ROUTE
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "arap-voucher-invoice-bill"
_PZ = "AR0000000000042"
_PICK = avb.Pick("5", "C900001", "美元", "7.13570000", "1122", "6601", "6602", "D901", "P900001")
_MEMO = "CO桥回归发票加应收单"
_ROWS = [
    f"27|1122|7135.70|0.00|美元|1000.00|0.00|7.1357000000|C900001|{_MEMO}",
    f"R0|1122|7492.49|0.00|美元|1050.00|0.00|7.1357000000|C900001|{_MEMO}",
    f"27|600104|0.00|7135.70||0.00|0.00|0.0000000000||{_MEMO}",
    f"R0|6601|-7135.70|0.00||0.00|0.00|0.0000000000||{_MEMO}",
    f"R0|6602|0.00|356.79||0.00|0.00|0.0000000000||{_MEMO}",
]
_CODES = {"27": "E2EBILL_77", "R0": "YS1"}
_MARKS = [
    "27|E2EBILL_77|1|1122|C900001|7135.70|1000.00|27|E2EBILL_77|1122|C900001|7135.70|1000.00",
    "R0|YS1|2|1122|C900001|7492.49|1050.00|R0|YS1|1122|C900001|7492.49|1050.00",
]
_BEFORE = "3|100.00|10.00|1|2||0"
_AFTER = "5|14728.19|2060.00|2|7|张三|1"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _docs(note: str) -> list[dict]:
    """凭证的来源单据；预览里应收单的单号是临时的。"""
    return [
        {"type": "sale_invoice", "id": 77, "code": "E2EBILL_77", "vouch_type": "27"},
        {"type": "ar_bill", "id": 90, "code": note, "vouch_type": "R0"},
    ]


def _income(note: str, account: str) -> list[dict]:
    """发票一行、应收单两行；account 是发票行的科目。"""
    rows = (("E2EBILL_77", 501, 7135.7, "600101", account, 3), (note, 801, 7135.7, "6601", "6601", 4), (note, 802, 356.79, "6602", "6602", 5))
    keys = ("bill_code", "line_id", "amount", "default_account", "account", "entry")
    return [{**dict(zip(keys, row, strict=True)), "overridden": row[3] != row[4]} for row in rows]


def _note_plan(account: str = "6601", debit: float = 0, credit: float = 7135.7) -> dict:
    """应收单单独制单的分录；缺省是引擎与桥都给的贷方正数。"""
    lines = (("1122", 7492.49, 0), (account, debit, credit), ("6602", 0, 356.79))
    return {"lines": [dict(zip(("account", "debit", "credit"), line, strict=True)) for line in lines]}


def _voucher(lines: list[dict], account: str = "600104") -> dict:
    """预演的计划凭证；没改写时发票的收入分录是默认科目。"""
    shown = [{**line, "account": account} if line["account"] == "600104" else line for line in lines]
    return {"lines": shown, "sources": _docs("PREVIEWABCDEF"), "income_lines": _income("PREVIEWABCDEF", account)}


def _lines(plan: bool) -> list[dict]:
    lines = []
    for row in _ROWS:
        kind, account, debit, credit, cur, debit_fc, credit_fc, rate, cus, digest = row.split("|")
        code = "E2EBILL_77" if kind == "27" else "PREVIEWABCDEF" if plan else "YS1"
        line = {"account": account, "debit": float(debit), "credit": float(credit), "digest": digest, "bill_code": code}
        if cus:
            line["customer"] = cus
        if cur:
            line.update({"currency": cur, "rate": float(rate)})
            line.update({"fc": float(debit_fc)} if plan else {"debit_fc": float(debit_fc), "credit_fc": float(credit_fc)})
        lines.append(line)
    return lines


class _Client:
    """按路由回答的假桥：预演组合给计划分录，正式组合与单路由都成功；只给类型的取消制单 409。"""

    def __init__(self, planned: list[dict] | None = None, stuck: str = "", lax: bool = False, redone: dict | None = None) -> None:
        self.lax = lax
        self.redone = redone or _note_plan("6601", -7135.7, 0)
        self.planned = planned if planned is not None else _lines(True)
        self.stuck = stuck
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        if route == COMPOSE_ROUTE:
            account = "600104" if "income_accounts" in fields["steps"][-1]["body"] else "600101"
            plan = {"dry_run": True, "detail": {"voucher": _voucher(self.planned, account)}}
            return {"ok": True, "steps": [{"result": plan if fields["dry_run"] else {"ok": True}} for _step in fields["steps"]]}
        if route == "/v1/vouchers/create":
            return {"ok": True, "id": 90, "code": "YS1"}
        if route == "/v1/arap/voucher":
            return self._make(fields)
        if route == "/v1/arap/voucher/redo":
            return {"ok": True, "after": self.redone["lines"]}
        if self.stuck and fields.get("action") == self.stuck:
            raise U8CoError(409, "u8_rejected", "不能弃审")
        if route == "/v1/arap/voucher/delete" and "type" in fields and "ids" not in fields:
            raise U8CoError(409, "state_mismatch", "凭证还引用了应收单")
        return {"ok": True, "detail": {"sources": [{"type": "sale_invoice", "id": 77}, {"type": "ar_bill", "id": 90}]}}

    def _make(self, fields: dict) -> dict:
        if "ids" not in fields:
            return self._note(fields)
        income = fields.get("income_accounts")
        if fields.get("opposite_accounts") not in (None, ["6601"]):
            raise U8CoError(400, "bad_request", "科目在本次凭证上没有对方分录", "opposite_accounts.0")
        if income not in (None, {"501": "600104"}) and not self.lax:
            key = next(iter(income))
            raise U8CoError(400, "bad_request", "发票行不属于本次制单的发票", f"income_accounts.{key}")
        if fields.get("dry_run"):
            return {"ok": True, "dry_run": True, "detail": {"voucher": _voucher(self.planned, "600101")}}
        return {"ok": True, "pz_id": _PZ, "lines": _lines(False), "bills": _docs("YS1"), "income_lines": _income("YS1", "600104")}


    @staticmethod
    def _note(fields: dict) -> dict:
        if fields.get("dry_run"):
            return {"ok": True, "detail": {"voucher": _note_plan()}}
        return {"ok": True, "pz_id": "AR0000000000041", **_note_plan("6601", -7135.7, 0)}


class _Sql:
    """现状依次为：开始、两次预演后、制单后、退回后；凭证分录退回后为空。"""

    target = "600104"

    def __init__(self, pick: str = "|".join(_PICK), last: str = _BEFORE, refs: str = "0", numbers: str = "|7") -> None:
        self.pick = pick
        self.ledger = [_BEFORE, _BEFORE, _BEFORE, _AFTER, last]
        self.gl = [_ROWS, []]
        self.deleted = 0
        self.refs = refs
        self.numbers = ["|7", numbers, "|7", "|7"]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        if "CROSS APPLY" in query:
            rows = [self.pick] if self.pick else []
        elif "FROM dbo.code AS c WHERE c.iyear = 2026" in query:
            rows = [self.target]
        elif "INSERT INTO dbo.SaleBillVouch" in query:
            rows = ["77"]
        elif "DELETE FROM dbo.SaleBillVouch" in query:
            self.deleted += 1
            rows = ["1"]
        elif "FROM dbo.VoucherHistory" in query:
            rows = [self.numbers.pop(0)]
        elif "FROM dbo.SaleBillVouch AS h WHERE h.SBVID = 77" in query and "ccus_id" not in query:
            rows = [self.refs]
        elif "GROUP BY d.cVouchType" in query:
            rows = _MARKS
        elif "ORDER BY g.inid" in query:
            rows = self.gl.pop(0)
        else:
            rows = [self.ledger.pop(0)]
        return "".join(f"ROW:{row}\n" for row in rows)


def _env(client: _Client) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="x")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-12-24")


def _run(client: _Client, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return avb.voucher_bill(_env(client), CaseSpec(_NAME, "s"), Step("custom"))


class VoucherBillTests(unittest.TestCase):
    def test_registered_with_tags(self) -> None:
        self.assertEqual(known_names().count(_NAME), 1)
        spec = avb.voucher_bill_cases()[0]
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertTrue({"gl", "new:gl:转", "new:ar_bill", "w:sale_invoice"} <= auto_tags(spec))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in q.voucher_bill_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        for bad in (lambda: q.lines_sql("GL1"), lambda: q.ledger_sql("C'", "1"), lambda: q.ledger_sql("C1", "0"), lambda: q.pick_sql(26)):
            with self.assertRaises(ValueError):
                bad()

    def test_bill_body_gives_foreign_amounts_only(self) -> None:
        body = avb.bill_body(_PICK, "2026-12-24")
        self.assertEqual((body["head"]["cexch_name"], body["head"]["iExchRate"]), ("美元", "7.13570000"))
        self.assertEqual([(row["cCode"], row["iAmount_f"]) for row in body["lines"]], [("6601", 1000), ("6602", 50)])
        self.assertTrue(all("iAmount" not in row and "cexch_name" not in row for row in body["lines"]))

    def test_bill_lines_are_checked(self) -> None:
        self.assertEqual(avb.bill_problem(_ROWS, _PICK), "")
        self.assertIn("应收单分录", avb.bill_problem([*_ROWS[:3], f"R0|6601|0.00|7135.70|美元|0.00|1000.00|7.1357|C900001|{_MEMO}", _ROWS[4]], _PICK))

    def test_marks_and_balance_are_checked(self) -> None:
        self.assertEqual(avb.marks_problem(_MARKS, _ROWS, _BEFORE, _AFTER), "")
        self.assertIn("合计", avb.marks_problem(_MARKS[:1], _ROWS, _BEFORE, _AFTER))
        self.assertIn("客户余额", avb.marks_problem(_MARKS, _ROWS, _BEFORE, _BEFORE))

    def test_customer_rate_and_digest_are_checked(self) -> None:
        self.assertEqual(avb.head_problem(_ROWS, _PICK), "")
        for old, new, needle in ((_MEMO, "别的摘要", "摘要"), ("C900001", "C900002", "客户"), ("7.1357", "7.2", "汇率")):
            self.assertIn(needle, avb.head_problem([_ROWS[0].replace(old, new), *_ROWS[1:]], _PICK))

    def test_every_source_points_to_its_own_entry(self) -> None:
        self.assertEqual(avb.source_problem(_MARKS, _CODES), "")
        swapped = _MARKS[1].replace("|R0|YS1|", "|27|E2EBILL_77|")
        self.assertIn("ino_id", avb.source_problem([_MARKS[0], swapped], _CODES))
        self.assertIn("来源单据", avb.source_problem(_MARKS[:1], _CODES))
        self.assertIn("来源单据", avb.source_problem(_MARKS, {**_CODES, "R0": "YS2"}))

    def test_preview_that_takes_a_number_fails(self) -> None:
        status, detail = _run(_Client(), _Sql(numbers="|8"))
        self.assertEqual(status, "FAIL")
        self.assertIn("占用了应收单单号", detail)

    def test_preview_voucher_and_way_back(self) -> None:
        client, sql = _Client(), _Sql()
        status, detail = _run(client, sql)
        self.assertEqual(status, "PASS", detail)
        composed = [fields for route, fields in client.calls if route == COMPOSE_ROUTE]
        self.assertEqual([fields["dry_run"] for fields in composed], [True, True, False])
        asked = [fields["steps"][-1]["body"].get("income_accounts") for fields in composed[:2]]
        self.assertEqual(asked, [None, {"501": "600104"}])
        self.assertEqual([fields["steps"][-1]["body"].get("opposite_accounts") for fields in composed[:2]], [None, ["6601"]])
        made = [fields for route, fields in client.calls if route == "/v1/arap/voucher"]
        both = [fields for fields in made if "ids" in fields]
        self.assertEqual([fields.get("income_accounts") for fields in both], [None, {"801": "600104"}, None, {"501": "600104"}])
        self.assertEqual([fields.get("opposite_accounts") for fields in both], [None, None, ["600104"], ["6601"]])
        alone = [fields for fields in made if "ids" not in fields]
        self.assertEqual([(fields.get("use_engine"), fields.get("opposite_accounts")) for fields in alone],
                         [(True, None), (None, None), (None, ["6601"])])
        self.assertEqual([step["path"] for step in composed[2]["steps"]],
                         ["arap/voucher/delete", "vouchers/verify", "vouchers/delete", "vouchers/verify"])
        self.assertEqual(sql.deleted, 1)

    def test_voucher_other_than_the_preview_fails_and_cleans_up(self) -> None:
        planned = _lines(True)
        planned[1]["debit"] = 1.0
        client, sql = _Client(planned), _Sql()
        status, detail = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("预览不同", detail)
        undone = [(route, fields.get("action")) for route, fields in client.calls[-4:]]
        self.assertEqual(undone, [("/v1/arap/voucher/delete", None), ("/v1/vouchers/verify", "unverify"),
                                  ("/v1/vouchers/delete", None), ("/v1/vouchers/verify", "arap_unverify")])
        self.assertEqual(sql.deleted, 1)

    def test_other_customer_rate_or_digest_than_the_preview_fails(self) -> None:
        for key, value in (("customer", "C900002"), ("rate", 7.2), ("digest", "别的摘要"), ("bill_code", "E2EBILL_77")):
            planned = _lines(True)
            planned[1][key] = value
            self.assertIn("预览不同", _run(_Client(planned), _Sql())[1], key)

    def test_the_clone_stays_while_the_ledger_still_refers_to_it(self) -> None:
        sql = _Sql(refs="2")
        status, detail = _run(_Client(), sql)
        self.assertEqual((status, sql.deleted), ("FAIL", 0))
        self.assertIn("没有删除", detail)
        planned = _lines(True)
        planned[1]["debit"] = 1.0
        sql = _Sql()
        status, detail = _run(_Client(planned, stuck="arap_unverify"), sql)
        self.assertEqual((status, sql.deleted), ("FAIL", 0))

    def test_overridden_income_row_is_checked(self) -> None:
        good, income = _voucher(_lines(True)), {"501": "600104"}
        self.assertEqual(avb.income_problem(good, "E2EBILL_77", income), "")
        self.assertIn("改写的发票行", avb.income_problem(_voucher(_lines(True), "600101"), "E2EBILL_77", income))
        self.assertIn("没有改写后", avb.income_problem({**good, "lines": good["lines"][:2]}, "E2EBILL_77", income))
        rows = [{**row, "overridden": True} for row in good["income_lines"]]
        self.assertIn("应收单", avb.income_problem({**good, "income_lines": rows}, "E2EBILL_77", income))

    def test_sides_of_the_note_alone_are_checked(self) -> None:
        plain = [("1122", avb._num(100), avb._num(0)), ("6601", avb._num(0), avb._num(100))]
        self.assertEqual(avb.note_problem(plain, list(plain), "6601"), "")
        self.assertIn("不同", avb.note_problem(plain, plain[:1], "6601"))
        turned = [plain[0], ("6601", avb._num(-100), avb._num(0))]
        self.assertIn("贷方正数", avb.note_problem(turned, turned, "6601"))
        status, detail = _run(_Client(redone=_note_plan()), _Sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("借方负数", detail)

    def test_a_row_of_the_bill_must_be_refused_as_key(self) -> None:
        status, detail = _run(_Client(lax=True), _Sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("应 400", detail)

    def test_no_other_income_account_is_not_applicable(self) -> None:
        client, sql = _Client(), _Sql()
        sql.target = ""
        self.assertEqual(_run(client, sql)[0], "N/A")
        self.assertEqual((sql.deleted, [route for route, _fields in client.calls]), (1, [COMPOSE_ROUTE]))

    def test_leftovers_and_missing_samples(self) -> None:
        self.assertEqual(_run(_Client(), _Sql(last=_AFTER))[0], "FAIL")
        self.assertEqual(_run(_Client(), _Sql(pick=""))[0], "N/A")


if __name__ == "__main__":
    unittest.main()
