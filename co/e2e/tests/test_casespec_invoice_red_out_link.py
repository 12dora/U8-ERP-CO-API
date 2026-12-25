"""销售发票退货行关联红字销售出库（sale-invoice-red-out-link）的登记、SQL 形状与回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import invoice_red_out_link as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.invoice_red_out_link_sql import (
    disp_out_id_sql,
    invoice_red_out_link_samples,
    out_line_sql,
    out_settled_raw_sql,
    pin_client_out_sql,
    sim_old_inv_row_sql,
    sim_old_orig_out_sql,
    sim_old_red_out_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_GEN = "/v1/vouchers/generate"
_PICK = "ROW:C900001|ST1|D01|P01|I0001|W01\n"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: dict[str, list], mixed: bool = True) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []
        self.mixed = mixed

    def meta(self) -> dict:
        return {"ok": True, "features": {"sale_invoice_mixed_return": self.mixed}}

    def call(self, route: str, fields: dict) -> dict:
        if fields.get("dry_run"):
            blue, back = (one["id"] for one in fields["sources"])
            return {"ok": True, "dry_run": True, "docs": [{"type": "dispatch", "id": blue}, {"type": "sale_return", "id": back}]}
        self.calls.append((route, dict(fields)))
        got = self.answers[route].pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]
        self.seen: list[str] = []

    def __call__(self, _env: object, query: str, _label: str) -> str:
        self.seen.append(query)
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:140])


def _env(client: object, steps: list[tuple[str, bool, str]] | None = None) -> SimpleNamespace:
    operator = SimpleNamespace(acc="999", year="2026", code="OP-001", password="pw")
    ctx = SimpleNamespace(add_step=lambda name, ok, note="": steps.append((name, ok, note))) if steps is not None else None
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={}, ctx=ctx)


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _client(mixed: bool = True) -> _Replay:
    gens = [_ok(id=doc) for doc in (20, 30, 40, 21, 31, 22, 32, 50, 51, 52, 53, 54)]
    answers = {
        "/v1/vouchers/create": [_ok(id=10)],
        "/v1/vouchers/verify": [_ok() for _ in range(8)],
        _GEN: gens,
        "/v1/vouchers/delete": [_ok(deleted=True) for _ in range(13)],
    }
    return _Replay(answers, mixed=mixed)


def _sql(
    mixed_ret_link: str = "ROW:303|XSR-01|XS-BLUE|01|-1.0000\n",
    old_del_orig: str = "ROW:2.0000\n",
    disp_outs: list[str] | None = None,
    pre_red_raw: str = "ROW:0.0000\n",
) -> _Sql:
    reads = list(disp_outs) if disp_outs is not None else ["ROW:301\n"] * 5
    pin_count = 1 + sum(1 for row in reads if row != "ROW:301\n")
    return _Sql(
        [
            ("FROM dbo.Warehouse", [_PICK]),
            ("FROM dbo.SO_SODetails", ["ROW:101\n", "ROW:101\n"]),
            ("WHERE x.DLID = 20", ["ROW:201\n"]),
            ("WHERE x.DLID = 21", ["ROW:202\n"]),
            ("WHERE x.DLID = 22", ["ROW:203\n"]),
            ("UPDATE dbo.DispatchLists SET isaleoutid = 301", ["ROW:1\n"] * pin_count),
            ("FROM dbo.DispatchLists WHERE iDLsID = 203", reads),
            ("WHERE r.iDLsID = 201", ["ROW:301|30|XS-ORIG|0.0000|2.0000\n"]),
            ("WHERE r.iDLsID = 202", ["ROW:302|31|XS-BLUE|0.0000|2.0000\n"]),
            ("WHERE r.iDLsID = 203", ["ROW:303|32|XSR-01|0.0000|-1.0000\n"]),
            ("UPDATE dbo.SaleBillVouchs SET isaleoutid = 301, cbsaleout = NULL", ["ROW:1\n"]),
            ("UPDATE dbo.rdrecords32 SET fSettleQty = ISNULL(fSettleQty, 0) - 1", ["ROW:1\n"]),
            ("UPDATE dbo.rdrecords32 SET fSettleQty =", ["ROW:1\n"]),
            ("CONVERT(decimal(28, 4), fSettleQty)), N''", [pre_red_raw]),
            ("WHERE b.SBVID = 50 AND b.iDLsID = 202", ["ROW:302|XS-BLUE|XS-BLUE|01|2.0000\n"]),
            ("WHERE b.SBVID = 50 AND b.iDLsID = 203", [mixed_ret_link]),
            ("WHERE b.SBVID = 51 AND b.iDLsID = 203", ["ROW:303|XSR-01|XSR-01|01|-1.0000\n"]),
            ("WHERE b.SBVID = 52 AND b.iDLsID = 203", ["ROW:301||XS-BLUE|01|-1.0000\n"]),
            ("WHERE b.SBVID = 53 AND b.iDLsID = 203", ["ROW:||XS-BLUE|01|-1.0000\n"]),
            ("WHERE b.SBVID = 54 AND b.iDLsID = 203", ["ROW:|||01|-1.0000\n"]),
            ("WHERE AutoID = 301", ["ROW:2.0000\n"] * 5 + ["ROW:1.0000\n", old_del_orig, "ROW:2.0000\n", "ROW:2.0000\n"]),
            ("WHERE AutoID = 302", ["ROW:2.0000\n", "ROW:0.0000\n", "ROW:0.0000\n", "ROW:2.0000\n", "ROW:0.0000\n"]),
            ("WHERE AutoID = 303", ["ROW:-1.0000\n", "ROW:0.0000\n", "ROW:-1.0000\n", "ROW:0.0000\n", "ROW:0.0000\n", "ROW:0.0000\n"]),
            ("WHERE h.SBVID = 50", ["ROW:0\n"]),
            ("WHERE h.SBVID = 51", ["ROW:0\n"]),
            ("WHERE h.SBVID = 52", ["ROW:0\n"]),
        ]
    )


def _run(client: _Replay, sql: _Sql, steps: list[tuple[str, bool, str]] | None = None) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.sale_invoice_red_out_link(_env(client, steps), _SPEC, _STEP)


def _sql_hits(seen: list[str], needle: str) -> list[int]:
    return [i for i, query in enumerate(seen) if needle in query]


def _by_route(calls: list[tuple[str, dict]], route: str) -> list[dict]:
    return [body for got, body in calls if got == route]


class RegistryTests(unittest.TestCase):
    def test_registered_once_and_reachable(self) -> None:
        (spec,) = m.invoice_red_out_link_cases()
        self.assertEqual(spec.name, "sale-invoice-red-out-link")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(spec.requires_login and spec.optional)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("w:sale_invoice", spec.tags)
        self.assertIn(spec.name, select_changed(["co/bridge/src/SaleOutLink.cs"], list(known_names())))

    def test_samples_pass_guard_and_reject_bad_ids(self) -> None:
        rows = sample_sql()
        for name, query in invoice_red_out_link_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertIn("ISNULL(r.iQuantity, 0) < 0", out_line_sql("10", True))
        self.assertIn("ISNULL(r.iQuantity, 0) > 0", out_line_sql("10", False))
        self.assertIn("FROM dbo.DispatchLists WHERE iDLsID = 10", disp_out_id_sql("10"))
        self.assertIn("fSettleQty = NULL", sim_old_red_out_sql("20", ""))
        self.assertIn("fSettleQty = 0.0000", sim_old_red_out_sql("20", "0.0000"))
        self.assertIn("cbsaleout = NULL", sim_old_inv_row_sql("30", "10", "20"))
        self.assertIn("ISNULL(fSettleQty, 0) - 1", sim_old_orig_out_sql("20", "1"))
        self.assertIn("CONVERT(decimal(28, 4), fSettleQty)), N''", out_settled_raw_sql("20"))
        bad_calls = (
            lambda: out_line_sql("0", True),
            lambda: pin_client_out_sql("x", "1"),
            lambda: pin_client_out_sql("1", "0"),
            lambda: disp_out_id_sql("0"),
            lambda: out_settled_raw_sql("-1"),
            lambda: sim_old_inv_row_sql("0", "1", "2"),
            lambda: sim_old_red_out_sql("1", "abc"),
            lambda: sim_old_orig_out_sql("1", "0"),
            lambda: sim_old_orig_out_sql("1", "-1"),
        )
        for bad in bad_calls:
            with self.assertRaises(ValueError):
                bad()


class ReplayTests(unittest.TestCase):
    def test_na_when_mixed_flag_disabled(self) -> None:
        client = _Replay({}, mixed=False)
        status, detail = _run(client, _Sql([]))
        self.assertEqual(status, "N/A")
        self.assertIn("allowMixedReturnInvoices", detail)
        self.assertEqual(client.calls, [])

    def test_full_rehearsal_passes_and_cleans_up(self) -> None:
        client = _client(mixed=True)
        sql = _sql()
        status, detail = _run(client, sql)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("XSR-01", detail)
        self.assertIn("XS-ORIG", detail)
        self.assertIn("(e)旧逻辑错票 52", detail)
        self.assertEqual(len(_sql_hits(sql.seen, "FROM dbo.DispatchLists WHERE iDLsID = 203")), 5)
        self.assertEqual(len(_sql_hits(sql.seen, "UPDATE dbo.DispatchLists SET isaleoutid = 301 WHERE iDLsID = 203")), 1)
        sim_inv = _sql_hits(sql.seen, "UPDATE dbo.SaleBillVouchs SET isaleoutid = 301, cbsaleout = NULL")[0]
        sim_red = _sql_hits(sql.seen, "UPDATE dbo.rdrecords32 SET fSettleQty = 0.0000 WHERE AutoID = 303")[0]
        sim_orig = _sql_hits(sql.seen, "UPDATE dbo.rdrecords32 SET fSettleQty = ISNULL(fSettleQty, 0) - 1")[0]
        self.assertTrue(sim_inv < sim_red < sim_orig)
        gen_calls = _by_route(client.calls, _GEN)
        self.assertEqual(len(gen_calls), 12)
        self.assertEqual(gen_calls[6]["source_type"], "sale_return")
        self.assertEqual(gen_calls[6]["type"], "sale_out")
        self.assertEqual(gen_calls[7]["sources"][1]["lines"][0]["quantity"], -1)
        self.assertEqual(gen_calls[8]["source_type"], "sale_return")
        self.assertEqual(gen_calls[8]["lines"][0]["quantity"], 1)
        self.assertEqual(gen_calls[9]["sources"][1]["lines"][0]["quantity"], -1)
        del_ids = [(body["type"], body["id"]) for body in _by_route(client.calls, "/v1/vouchers/delete")]
        self.assertEqual(
            del_ids,
            [
                ("sale_invoice", 50), ("sale_invoice", 51), ("sale_invoice", 52),
                ("sale_out", 32), ("sale_invoice", 53), ("sale_invoice", 54),
                ("sale_return", 22), ("sale_out", 31), ("dispatch", 21),
                ("sale_invoice", 40), ("sale_out", 30), ("dispatch", 20), ("sale_order", 10),
            ],
        )

    def test_repins_client_out_when_changed_and_handles_null_pre_red(self) -> None:
        client = _client(mixed=True)
        # (a) 前被红字出库生单清空、(d1) 前被红字出库删除改写：均触发重钉并复读确认。
        disp_outs = ["ROW:\n", "ROW:301\n", "ROW:301\n", "ROW:301\n", "ROW:303\n", "ROW:301\n", "ROW:301\n"]
        sql = _sql(disp_outs=disp_outs, pre_red_raw="ROW:\n")
        steps: list[tuple[str, bool, str]] = []
        status, detail = _run(client, sql, steps)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(len(steps), 2)
        self.assertIn("重钉 2 次", detail)
        self.assertEqual(len(_sql_hits(sql.seen, "UPDATE dbo.DispatchLists SET isaleoutid = 301")), 3)
        self.assertEqual(len(_sql_hits(sql.seen, "UPDATE dbo.rdrecords32 SET fSettleQty = NULL WHERE AutoID = 303")), 1)

    def test_fails_when_mixed_return_row_links_orig_blue_out(self) -> None:
        client = _client(mixed=True)
        sql = _sql(mixed_ret_link="ROW:301||XS-BLUE|01|-1.0000\n")
        status, detail = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("303", detail)
        self.assertIn("301", detail)

    def test_fails_when_orig_out_not_restored_after_old_logic_delete(self) -> None:
        client = _client(mixed=True)
        sql = _sql(old_del_orig="ROW:1.0000\n")
        status, detail = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("(e) 删旧逻辑错票后原蓝字出库恢复", detail)
        self.assertIn("301", detail)
        self.assertIn("应为 2，实际 1.0000", detail)


if __name__ == "__main__":
    unittest.main()
