"""应收凭证重做（arap_voucher_redo）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import arap_voucher_redo as avr
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.arap_voucher_redo_sql import digest_sql, key_sql, parity_sql, voucher_redo_samples
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("ar-voucher-redo", "s")
_STEP = Step("custom")
_INV = 31
_PZ = "AR0000000000042"
_X = "600109"
_H1 = "a" * 64
_H2 = "b" * 64
_REDO = "/v1/arap/voucher/redo"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _rows(digest: str) -> list[dict]:
    return [
        {"inid": 1, "account": "112201", "digest": digest, "debit": 226.0, "credit": 0, "qty": 0, "customer": "C900001"},
        {"inid": 2, "account": "600101", "digest": digest, "debit": 0, "credit": 200.0, "qty": 2, "item": "INV001"},
        {"inid": 3, "account": "222101", "digest": digest, "debit": 0, "credit": 26.0, "qty": 0},
    ]


def _made() -> dict:
    income = [
        {"line_id": 302, "default_account": "600101", "account": "600101", "entry": 2},
        {"line_id": 301, "default_account": "600101", "account": "600101", "entry": 2},
    ]
    lines = [{"entry": 1, "account": "112201", "customer": "C900001"}, {"entry": 2, "account": "600101", "customer": None},
             {"entry": 3, "account": "222101", "customer": None}]
    return {"ok": True, "pz_id": _PZ, "voucher": {"no": 5}, "income_lines": income, "lines": lines}


def _dry(hand_edited: bool = False, digest: str = avr._DIGEST) -> dict:
    voucher = {"no": 5, "pz_id": _PZ}
    return {"ok": True, "dry_run": True, "mode": "validate", "pz_id": _PZ, "voucher": voucher, "hand_edited": hand_edited,
            "rows_hash": _H1, "before": _rows("销售 示例客户"), "after": _rows(digest)}


def _split() -> dict:
    income = [{"line_id": 301, "entry": 2, "account": _X}, {"line_id": 302, "entry": 3, "account": "600101"}]
    return {"ok": True, "pz_id": _PZ, "hand_edited": False, "after_hash": _H2, "income_lines": income}


def _keep() -> dict:
    current = {"301": _X, "302": "600101"}
    return {"ok": True, "pz_id": _PZ, "hand_edited": False, "after_hash": _H2, "current_accounts": current, "reset_lines": [],
            "before": _rows(avr._DIGEST), "after": _rows(avr._DIGEST2)}


def _repair() -> dict:
    rows = _rows(avr._DIGEST2)
    return {"ok": True, "pz_id": _PZ, "repaired": False, "rows_hash": _H2, "after_hash": _H2, "before": rows, "after": list(rows)}


class _Replay:
    def __init__(self, answers: dict[str, list]) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers[route].pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:80])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-09-28", bag={})


def _pooled_keep() -> dict:
    """两行相同的发票改写一行后落在两个科目上：不在 current_accounts，在 pooled_accounts 成组。"""
    keep = _keep()
    keep["current_accounts"] = {}
    keep["pooled_accounts"] = [{"lines": [301, 302], "accounts": ["600101", _X]}]
    return keep


def _client(dry: dict | None = None, keep: dict | None = None, made: dict | None = None) -> _Replay:
    stale = U8CoError(409, "state_mismatch", "凭证在预览之后被改过，请重新预览后再提交")
    stale.detail = {"reason": "stale", "rows_hash": _H2}
    no_audit = U8CoError(403, "forbidden", "制单人不能审核自己的凭证")
    first = {"ok": True, "pz_id": _PZ, "hand_edited": False, "after_hash": _H2, "repaired": False}
    return _Replay({
        "/v1/vouchers/create": [{"ok": True, "id": 11}],
        "/v1/vouchers/generate": [{"ok": True, "id": 21}, {"ok": True, "id": 22}, {"ok": True, "id": _INV}],
        "/v1/vouchers/verify": [{"ok": True}] * 12,
        "/v1/vouchers/delete": [{"ok": True, "deleted": True}] * 4,
        "/v1/arap/voucher": [made or _made()],
        _REDO: [dry or _dry(), first, stale, _split(), keep or _keep(), _repair()],
        "/v1/gl/vouchers/verify": [no_audit],
        "/v1/arap/voucher/delete": [{"ok": True, "deleted": True}],
    })


_KEY = "ROW:2026|9|转|5\n"
_TOTALS = "ROW:226.00|226.00|12345\n"
_QTY_ROWS = "ROW:1|0|0.000000|0.000000\nROW:2|1|0.000000|1.000000\nROW:3|1|0.000000|1.000000\nROW:4|0|0.000000|0.000000\n"


def _sql(state: tuple[str, str] = ("ROW:1|3|7|41\n", "ROW:1|3|7|41\n"), parity: str = "0") -> _Sql:
    # 状态指纹：预演前后一对，repair 前后一对（正常凭证上不变）。
    fingerprints = list(state) + ["ROW:1|3|7|41\n"] * 2
    return _Sql([
        ("JOIN dbo.Warehouse AS w2", ["ROW:C900001|01|D901|P900001|INV001|01|02\n"]),
        ("SO_SODetails", ["ROW:1001\n", "ROW:1001\n"]),
        ("DispatchLists", ["ROW:2001\n", "ROW:2002\n"]),
        ("ORDER BY b.AutoID", ["ROW:301|01\nROW:302|02\n"]),
        ("MAX(g.ino_id)", [_KEY] * 4),
        ("ISNULL(SUM(g.md), 0)", [_TOTALS] * 4),
        ("CHECKSUM_AGG", fingerprints),
        ("bCusSupInput", [f"ROW:{parity}\n"] * 3),
        ("ISNULL(g.cdigest", ["ROW:0\n"]),
        ("FROM dbo.code AS c", [f"ROW:{_X}\n"]),
        ("ISNULL(g.mc, 0) <> 0", ["ROW:1\n"] * 2),
        ("ORDER BY g.inid", [_QTY_ROWS]),
        ("d.cPZid = N'", ["ROW:0\n"]),
    ])


def _run(client: _Replay, sql: _Sql, op=avr.voucher_redo) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return op(_env(client), _SPEC, _STEP)


class VoucherRedoTests(unittest.TestCase):
    def test_registered_with_tags(self) -> None:
        names = known_names()
        cases = avr.voucher_redo_cases()
        self.assertEqual([case.name for case in cases], ["ar-voucher-redo", "ar-voucher-redo-refuse", "ar-voucher-redo-bad"])
        for case in cases:
            self.assertEqual(names.count(case.name), 1)
            self.assertTrue(ops_run.has_op(case.steps[0].sql_name))
            self.assertIn(_REDO, case.routes)
        self.assertTrue({"gl", "new:gl:转", "new:sale_invoice"} <= auto_tags(cases[0]))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in voucher_redo_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("bPCSedit", parity_sql(_PZ))
        for bad in (lambda: key_sql("GL1"), lambda: digest_sql(_PZ, "a'b"), lambda: digest_sql(_PZ, "")):
            with self.assertRaises(ValueError):
                bad()

    def test_no_stock_is_na(self) -> None:
        status, detail = _run(_Replay({}), _Sql([("JOIN dbo.Warehouse AS w2", [""])]))
        self.assertEqual(status, "N/A")
        self.assertIn("两个", detail)

    def test_dry_redo_split_delete_and_cleanup(self) -> None:
        client = _client()
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        sent = [fields for route, fields in client.calls if route == _REDO]
        self.assertEqual([body.get("dry_run") for body in sent], [True, None, None, None, None, None])
        self.assertEqual([body.get("digest") for body in sent[:3]], [avr._DIGEST] * 3)
        self.assertEqual(sent[1]["expect"], {"rows_hash": _H1})
        self.assertEqual(sent[2]["expect"], {"rows_hash": _H1})
        self.assertEqual(sent[3]["income_accounts"], {"301": _X})
        self.assertEqual(sent[3]["expect"], {"rows_hash": _H2})
        self.assertEqual(sent[4]["digest"], avr._DIGEST2)
        self.assertNotIn("income_accounts", sent[4])
        self.assertIs(sent[5]["repair"], True)
        calls = [(route, fields.get("action"), fields.get("id")) for route, fields in client.calls]
        start = calls.index(("/v1/arap/voucher/delete", None, None))
        self.assertEqual(calls[start + 1:start + 4], [
            ("/v1/vouchers/verify", "arap_unverify", _INV),
            ("/v1/vouchers/verify", "unverify", _INV),
            ("/v1/vouchers/delete", None, _INV),
        ])

    def test_unmerged_voucher_fails_after_cancel(self) -> None:
        made = _made()
        made["lines"].insert(1, {"entry": 2, "account": "112201", "customer": "C900001"})
        client = _client(made=made)
        status, detail = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("往来分录应合成 1 条，实际 2 条", detail)
        self.assertIn("/v1/arap/voucher/delete", [route for route, _fields in client.calls])
        made = _made()
        made["income_lines"][1]["entry"] = 3
        status, detail = _run(_client(made=made), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("两行收入应合成一条分录", detail)

    def test_keep_accepts_pooled_lines(self) -> None:
        status, detail = _run(_client(keep=_pooled_keep()), _sql())
        self.assertEqual(status, "PASS", detail)

    def test_keep_pooled_without_target_fails(self) -> None:
        keep = _pooled_keep()
        keep["pooled_accounts"][0]["accounts"] = ["600101", "600101"]
        status, detail = _run(_client(keep=keep), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("pooled_accounts", detail)

    def test_keep_reset_lines_named(self) -> None:
        keep = _keep()
        keep["reset_lines"] = [301, 302]
        keep["after"] = keep["after"][:2]
        status, detail = _run(_client(keep=keep), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("reset_lines=[301, 302]", detail)

    def test_audited_voucher_409_carries_the_read_only_view(self) -> None:
        client = _client()
        refused = U8CoError(409, "state_mismatch", "凭证已审核")
        refused.detail = {"before": _rows("x"), "rows_hash": _H2}
        client.answers[_REDO].append(refused)
        client.answers["/v1/gl/vouchers/verify"] = [{"ok": True}]
        client.answers["/v1/gl/vouchers/unverify"] = [{"ok": True}]
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        self.assertIn("已审核凭证 409 带只读视图", detail)
        self.assertEqual([route for route, _f in client.calls if "gl/vouchers" in route], ["/v1/gl/vouchers/verify", "/v1/gl/vouchers/unverify"])

    def test_dry_run_that_changes_the_voucher_fails(self) -> None:
        status, detail = _run(_client(), _sql(state=("ROW:1|3|7|41\n", "ROW:2|0|7|42\n")))
        self.assertEqual(status, "FAIL")
        self.assertIn("指纹", detail)

    def test_dry_run_that_changes_amounts_fails(self) -> None:
        dry = _dry()
        dry["after"][1]["account"] = _X
        status, detail = _run(_client(dry), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("不应变化", detail)

    def test_parity_problem_fails(self) -> None:
        status, detail = _run(_client(), _sql(parity="2"))
        self.assertEqual(status, "FAIL")
        self.assertIn("问题数为 2", detail)

    def test_refuse_needs_the_sale_invoice_message(self) -> None:
        refused = U8CoError(409, "state_mismatch", "只能重做销售发票生成的凭证（该凭证引用的单据类型 48），请在 U8 客户端修改")
        client = _Replay({_REDO: [refused]})
        status, detail = _run(client, _Sql([("coutbillsign = N'48'", ["ROW:AR0000000000077\n"])]), avr.voucher_redo_refuse)
        self.assertEqual(status, "PASS", detail)
        self.assertIs(client.calls[0][1]["dry_run"], True)
        empty = _run(_Replay({}), _Sql([("coutbillsign = N'48'", ["ROW:\n"])]), avr.voucher_redo_refuse)
        self.assertEqual(empty[0], "N/A")

    def test_bad_bodies_are_400(self) -> None:
        bad = U8CoError(400, "bad_request", "请求参数无效")
        client = _Replay({_REDO: [bad] * 5})
        status, detail = _run(client, _Sql([]), avr.voucher_redo_bad)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([fields["flag"] for _route, fields in client.calls], ["AP", "AR", "AR", "AR", "AR"])


if __name__ == "__main__":
    unittest.main()
