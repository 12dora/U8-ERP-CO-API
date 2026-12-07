"""多行发票按整张核销用例（writeoff_multi）的登记、SQL 和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags, conflicts
from co.e2e.casespec.writeoff import hx_cases
from co.e2e.casespec.writeoff_multi import WRITEOFF_MULTI_OPS, multi_run, writeoff_multi_cases
from co.e2e.casespec.writeoff_multi_sql import multi_pick_sql, multi_samples, multi_state_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "ar-writeoff-multi"
_ROUTE = "/v1/arap/writeoff"
_CANCEL = "/v1/arap/writeoff/cancel"
_SQL = "co.e2e.casespec.writeoff_multi.run_guarded"
_SPEC = CaseSpec(_NAME, "s")
_OK = {"ok": True}
_BEFORE = "500.00|30.00|10.00|20.00|0|0"
# 挑单、核销前、预演后、部分核销后、取消后、全额核销后、取消后、超额被拒后。
_ROWS = ["11|12|13|14|15", _BEFORE, _BEFORE, "489.00|19.00|0.00|19.00|2|0", _BEFORE, "470.00|0.00|0.00|0.00|2|0", _BEFORE,
         _BEFORE]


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
        got = self.answers.pop(0) if self.answers else {"ok": True}
        if isinstance(got, U8CoError):
            raise got
        return got


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-02", bag={})


def _row(cell: str) -> str:
    return "ROW:" + cell + "\n" if cell else ""


def _item(amount: float, remaining: float, lines: list[tuple[int, float]], line_id: int | None = None) -> dict:
    return {
        "type": "sale_invoice", "id": 13, "line_id": line_id, "amount": amount, "remaining": remaining,
        "lines": [{"line_id": line, "amount": value} for line, value in lines],
    }


def _written(item: dict, digits: str) -> dict:
    return {"ok": True, "cancel_no": "HXAR" + digits, "items": [item]}


def _answers() -> list:
    dry = {"ok": True, "dry_run": True, "mode": "rollback",
           "detail": {"writeoff": {"items": [_item(30, 0, [(14, 10), (15, 20)])]}}}
    return [
        dry,
        _written(_item(11, 19, [(14, 10), (15, 1)]), "0000000007"),
        _OK,
        _written(_item(30, 0, [(14, 10), (15, 20)]), "0000000008"),
        _OK,
        U8CoError(409, "state_mismatch", "销售发票 SOZP0000000001 的核销金额超过未核销余额 30.00"),
    ]


def _run(answers: list, rows: list[str]) -> tuple[tuple[str, str], _Replay]:
    client = _Replay(answers)
    with mock.patch(_SQL, side_effect=[_row(cell) for cell in rows]):
        return multi_run(_env(client), _SPEC, None), client  # type: ignore[arg-type]


class MultiCatalogTests(unittest.TestCase):
    def test_case_registered_with_op_tags_and_routes(self) -> None:
        (spec,) = writeoff_multi_cases()
        self.assertEqual(spec.name, _NAME)
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertEqual(spec.routes, (_ROUTE, _CANCEL))
        self.assertTrue(spec.requires_login and spec.optional)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertEqual(set(WRITEOFF_MULTI_OPS), {"hxm_multi_ar"})

    def test_conflicts_with_the_plain_writeoff_case(self) -> None:
        plain = {spec.name: auto_tags(spec) for spec in hx_cases()}
        self.assertTrue(conflicts(auto_tags(writeoff_multi_cases()[0]), plain["ar-writeoff"]))

    def test_changed_writeoff_files_pick_the_case(self) -> None:
        catalog = list(known_names())
        for path in ("co/bridge/src/ArapWriteoffPlan.cs", "co/bridge/src/ArapWriteoffMerge.cs"):
            self.assertIn(_NAME, select_changed([path], catalog), path)


class MultiSqlTests(unittest.TestCase):
    def test_reads_pass_the_guard_and_are_in_samples(self) -> None:
        rows = sample_sql()
        for name, query in multi_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn("N'ROW:'", query)
            self.assertIn((name, query), rows)

    def test_pick_and_state_shape(self) -> None:
        pick = multi_pick_sql()
        for part in ("HAVING COUNT(*) = 2 AND MIN(o.bal) >= 2 AND MIN(o.line) > 0", "s.cCusCode = inv.dw", "b.iRAmt_f >= inv.tot", "ISNULL(b.bPrePay, 0) = 0", "bflag_AR"):
            self.assertIn(part, pick)
        state = multi_state_sql(12, 13, (14, 15))
        for part in ("b.ID = 12", "s.SBVID = 13", "d.iBVid = 14", "d.iBVid = 15", "cProcStyle = N'9P'", "HAVING SUM("):
            self.assertIn(part, state)

    def test_rejects_bad_ids(self) -> None:
        for bad in (0, -1, 2147483648, "12", True):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                multi_state_sql(bad, 1, (2, 3))  # type: ignore[arg-type]
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                multi_state_sql(1, 1, (2, bad))  # type: ignore[arg-type]


class MultiRunTests(unittest.TestCase):
    def test_full_cycle_passes(self) -> None:
        (status, detail), client = _run(_answers(), _ROWS)
        self.assertEqual(status, "PASS", detail)
        routes = [route for route, _sent in client.calls]
        self.assertEqual(routes, [_ROUTE, _ROUTE, _CANCEL, _ROUTE, _CANCEL, _ROUTE])
        dry, partial, cancel, full, _cancel2, over = (sent for _route, sent in client.calls)
        self.assertEqual(dry["receipt"], {"type": "ar_receipt", "id": 11, "line_id": 12})
        self.assertTrue(dry["dry_run"])
        # 预演按行倒序给两项（第二行在前），全额按行正序；部分核销和超额不带 line_id（整张）。
        self.assertEqual([(i["line_id"], i["amount"]) for i in dry["items"]], [(15, 20.0), (14, 10.0)])
        self.assertEqual(partial["items"], [{"type": "sale_invoice", "id": 13, "amount": 11.0}])
        self.assertNotIn("dry_run", partial)
        self.assertEqual(cancel["cancel_no"], "HXAR0000000007")
        self.assertEqual([(i["line_id"], i["amount"]) for i in full["items"]], [(14, 10.0), (15, 20.0)])
        self.assertEqual(over["items"], [{"type": "sale_invoice", "id": 13, "amount": 30.01}])

    def test_na_without_data(self) -> None:
        (status, detail), client = _run([], [""])
        self.assertEqual(status, "N/A")
        self.assertIn("两行", detail)
        self.assertEqual(client.calls, [])

    def test_old_bridge_refusal_fails(self) -> None:
        # 旧桥：一张发票按行两个 vouch，U8 分摊后第一行为负，事务里核对 409（已回滚）。
        refused = U8CoError(409, "u8_rejected", "U8 核销后余额不符：销售发票 SOZP0000000001 余额 -10.00")
        (status, detail), client = _run([refused], _ROWS[:2])
        self.assertEqual(status, "FAIL")
        self.assertIn("预演应 200", detail)
        self.assertEqual(len(client.calls), 1)

    def test_wrong_split_fails_and_cancels(self) -> None:
        answers = _answers()
        answers[1] = _written(_item(11, 19, [(15, 11)]), "0000000007")
        (status, detail), client = _run(answers, _ROWS[:3])
        self.assertEqual(status, "FAIL")
        self.assertIn("lines", detail)
        route, sent = client.calls[-1]
        self.assertEqual((route, sent["cancel_no"]), (_CANCEL, "HXAR0000000007"))

    def test_balances_not_moved_fails_and_cancels(self) -> None:
        rows = _ROWS[:3] + ["489.00|19.00|1.00|18.00|2|0"]
        (status, detail), client = _run(_answers()[:2] + [_OK], rows)
        self.assertEqual(status, "FAIL")
        self.assertIn("整张部分核销", detail)
        self.assertEqual(client.calls[-1][0], _CANCEL)

    def test_split_merged_into_more_items_fails(self) -> None:
        answers = _answers()
        answers[3] = {"ok": True, "cancel_no": "HXAR0000000008", "items": [_item(10, 20, []), _item(20, 0, [])]}
        (status, detail), client = _run(answers, _ROWS[:5])
        self.assertEqual(status, "FAIL")
        self.assertIn("一项", detail)
        self.assertEqual(client.calls[-1][1]["cancel_no"], "HXAR0000000008")

    def test_over_written_by_mistake_is_cancelled(self) -> None:
        answers = _answers()
        answers[5] = {"ok": True, "cancel_no": "HXAR0000000009", "items": []}
        (status, detail), client = _run(answers, _ROWS[:7])
        self.assertEqual(status, "FAIL")
        self.assertIn("超过整张", detail)
        self.assertEqual((client.calls[-1][0], client.calls[-1][1]["cancel_no"]), (_CANCEL, "HXAR0000000009"))

    def test_socket_error_after_write_is_compensated(self) -> None:
        answers = _answers()
        answers[2] = OSError("connection reset")
        client = _Replay(answers)

        def boom(route: str, fields: dict) -> dict:
            client.calls.append((route, dict(fields)))
            got = client.answers.pop(0) if client.answers else {"ok": True}
            if isinstance(got, BaseException):
                raise got
            return got

        client.call = boom  # type: ignore[method-assign]
        with mock.patch(_SQL, side_effect=[_row(cell) for cell in _ROWS[:4]]):
            status, detail = multi_run(_env(client), _SPEC, None)  # type: ignore[arg-type]
        self.assertEqual(status, "FAIL", detail)
        self.assertEqual(client.calls[-1][1]["cancel_no"], "HXAR0000000007")
