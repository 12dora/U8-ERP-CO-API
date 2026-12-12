"""销售发票制单改写收入科目（arap_voucher_income）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import copy
import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import arap_voucher_income as avi
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.arap_voucher_income_sql import account_sql, left_sql, voucher_income_samples
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "ar-voucher-income"
_SPEC = CaseSpec(_NAME, "s")
_STEP = Step("custom")
_INV = 31
_PZ = "AR0000000000042"
_X = "600109"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _income(line: int, account: str, entry: int, overridden: bool) -> dict:
    return {"bill_code": "SOZP0000000001", "line_id": line, "inventory": "INV001", "amount": 100.0,
            "default_account": "600101", "account": account, "overridden": overridden, "entry": entry}


def _lines(revenue: list[tuple[str, float]]) -> list[dict]:
    rows = [{"entry": 1, "account": "112201", "debit": 226.0, "credit": 0, "digest": "销售 示例客户", "customer": "C900001"}]
    for n, (account, credit) in enumerate(revenue, start=2):
        rows.append({"entry": n, "account": account, "debit": 0, "credit": credit, "digest": "销售 示例客户"})
    rows.append({"entry": len(rows) + 1, "account": "222101", "debit": 0, "credit": 26.0, "digest": "销售 示例客户"})
    return rows


def _dry(income: list[dict], lines: list[dict]) -> dict:
    voucher = {"lines": lines, "income_lines": income, "arap_verify_simulated": [_INV]}
    return {"ok": True, "dry_run": True, "detail": {"voucher": voucher}}


def _base() -> dict:
    return _dry([_income(101, "600101", 2, False), _income(102, "600101", 2, False)], _lines([("600101", 200.0)]))


def _split() -> dict:
    return _dry([_income(101, _X, 2, True), _income(102, "600101", 3, False)], _lines([(_X, 100.0), ("600101", 100.0)]))


def _joined(qty: float | None = 2.0) -> dict:
    lines = _lines([(_X, 200.0)])
    if qty is not None:
        lines[1]["qty"] = qty
    return _dry([_income(101, _X, 2, True), _income(102, _X, 2, True)], lines)


def _written(split: dict) -> dict:
    voucher = split["detail"]["voucher"]
    lines = [{**row, "bill_code": "SOZP0000000001", "dept": None} for row in voucher["lines"]]
    return {"ok": True, "pz_id": _PZ, "lines": lines, "income_lines": copy.deepcopy(voucher["income_lines"])}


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


def _client(written: dict | None = None, deleted: list | None = None, joined: dict | None = None) -> _Replay:
    split = _split()
    return _Replay({
        "/v1/vouchers/create": [{"ok": True, "id": 11}],
        "/v1/vouchers/generate": [{"ok": True, "id": 21}, {"ok": True, "id": 22}, {"ok": True, "id": _INV}],
        "/v1/vouchers/verify": [{"ok": True}] * 12,
        "/v1/vouchers/delete": deleted or [{"ok": True, "deleted": True}] * 4,
        "/v1/arap/voucher": [_base(), split, joined or _joined(), written or _written(split)],
        "/v1/arap/voucher/delete": [{"ok": True, "deleted": True}],
    })


# 回读的凭证行：应收、X（改写，1 个）、600101（1 个）、销项税；第 2、3 行科目有计量单位。
_QTY_ROWS = "ROW:1|0|0.000000|0.000000\nROW:2|1|0.000000|1.000000\nROW:3|1|0.000000|1.000000\nROW:4|0|0.000000|0.000000\n"


def _sql(left: str = "0", qty_rows: str = _QTY_ROWS, measure: str = "1") -> _Sql:
    return _Sql([
        ("JOIN dbo.Warehouse AS w2", ["ROW:C900001|01|D901|P900001|INV001|01|02\n"]),
        ("SO_SODetails", ["ROW:1001\n", "ROW:1001\n"]),
        ("DispatchLists", ["ROW:2001\n", "ROW:2002\n"]),
        ("ORDER BY b.AutoID", ["ROW:101|01\nROW:102|02\n"]),
        ("ISNULL(h.cVerifier, N'')", ["ROW:0\n"] * 3),
        ("FROM dbo.code AS c", [f"ROW:{_X}\n"]),
        ("dbo.Ap_CancelNo", ["ROW:41\n"] * 6),
        ("dbo.code AS m", [f"ROW:{measure}\n"]),
        ("ORDER BY g.inid", [qty_rows]),
        ("d.cPZid = N'", [f"ROW:{left}\n"]),
    ])


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return avi.voucher_income(_env(client), _SPEC, _STEP)


class VoucherIncomeTests(unittest.TestCase):
    def test_registered_with_tags(self) -> None:
        self.assertEqual(known_names().count(_NAME), 1)
        spec = avi.voucher_income_cases()[0]
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertTrue({"gl", "new:gl:转", "new:sale_invoice"} <= auto_tags(spec))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in voucher_income_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("NOT IN (N'600101')", account_sql("2026", "6001", ("600101",)))
        for bad in (lambda: account_sql("26", "6001", ()), lambda: account_sql("2026", "60'1", ()), lambda: left_sql("GL1")):
            with self.assertRaises(ValueError):
                bad()

    def test_no_stock_is_na(self) -> None:
        status, detail = _run(_Replay({}), _Sql([("JOIN dbo.Warehouse AS w2", [""])]))
        self.assertEqual(status, "N/A")
        self.assertIn("两个", detail)

    def _pass_or_fail(self, status: str, detail: str) -> None:
        self.assertEqual(status, "PASS", detail)

    def test_preview_override_write_and_cleanup(self) -> None:
        client = _client()
        status, detail = _run(client, _sql())
        self._pass_or_fail(status, detail)
        sent = [fields for route, fields in client.calls if route == "/v1/arap/voucher"]
        self.assertEqual([body.get("with_arap_verify") for body in sent], [True, True, True, None])
        self.assertEqual(sent[1]["income_accounts"], {"101": _X})
        self.assertEqual(sent[2]["income_accounts"], {"101": _X, "102": _X})
        self.assertEqual(sent[3]["income_accounts"], {"101": _X})
        self.assertNotIn("dry_run", sent[3])
        calls = [(route, fields.get("action"), fields.get("id")) for route, fields in client.calls]
        start = calls.index(("/v1/arap/voucher/delete", None, None))
        self.assertEqual(calls[start + 1:start + 4], [
            ("/v1/vouchers/verify", "arap_unverify", _INV),
            ("/v1/vouchers/verify", "unverify", _INV),
            ("/v1/vouchers/delete", None, _INV),
        ])
        self.assertEqual(calls[-1], ("/v1/vouchers/delete", None, 11))

    def test_invoice_delete_409_leaves_rest_to_snapshot(self) -> None:
        refused = U8CoError(409, "state_mismatch", "发票已有开票数量")
        client = _client(deleted=[refused])
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        self.assertIn("快照还原", detail)
        deletes = [fields.get("id") for route, fields in client.calls if route == "/v1/vouchers/delete"]
        self.assertEqual(deletes, [_INV])

    def test_preview_that_consumes_pz_fails(self) -> None:
        sql = _sql()
        sql.answers = [(key, ["ROW:41\n", "ROW:42\n"] if key == "dbo.Ap_CancelNo" else rows) for key, rows in sql.answers]
        status, detail = _run(_client(), sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("外部业务号计数从 41 变成 42", detail)

    def test_written_qty_missing_fails_after_cancel(self) -> None:
        rows = _QTY_ROWS.replace("ROW:2|1|0.000000|1.000000", "ROW:2|1|0.000000|0.000000")
        client = _client()
        status, detail = _run(client, _sql(qty_rows=rows))
        self.assertEqual(status, "FAIL")
        self.assertIn("第 2 行分录数量回读", detail)
        self.assertIn("/v1/arap/voucher/delete", [route for route, _fields in client.calls])

    def test_unmerged_default_preview_fails(self) -> None:
        base = _base()
        voucher = base["detail"]["voucher"]
        voucher["lines"].insert(1, {**voucher["lines"][0], "entry": 2})
        client = _client()
        client.answers["/v1/arap/voucher"][0] = base
        status, detail = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("往来分录应合成 1 条，实际 2 条", detail)
        base = _base()
        base["detail"]["voucher"]["income_lines"][1]["entry"] = 3
        client = _client()
        client.answers["/v1/arap/voucher"][0] = base
        status, detail = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("两行收入应合成一条分录", detail)

    def test_joined_split_fails_even_without_option(self) -> None:
        joined = _joined()
        joined["detail"]["voucher"]["income_lines"][1]["entry"] = 3
        status, detail = _run(_client(joined=joined), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("同一条分录", detail)

    def test_merged_preview_qty(self) -> None:
        status, detail = _run(_client(joined=_joined(1.0)), _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("预演数量应为 2", detail)
        plain = _QTY_ROWS.replace("|1|", "|0|").replace("1.000000", "0.000000")
        status, detail = _run(_client(joined=_joined(None)), _sql(qty_rows=plain, measure="0"))
        self.assertEqual(status, "PASS", detail)
        self.assertIn("没有计量单位", detail)

    def test_written_differs_from_preview_fails_after_cancel(self) -> None:
        written = _written(_split())
        written["lines"][1]["account"] = "600101"
        client = _client(written)
        status, detail = _run(client, _sql())
        self.assertEqual(status, "FAIL")
        self.assertIn("与预览不同", detail)
        self.assertIn("/v1/arap/voucher/delete", [route for route, _fields in client.calls])


if __name__ == "__main__":
    unittest.main()
