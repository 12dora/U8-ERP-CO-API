"""多张发货单合开销售发票、协议不同（invoice_credit_mixed）的回放核对。不连接服务器。"""

from __future__ import annotations

import re
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import invoice_credit_mixed as m
from co.e2e.casespec import invoice_credit_sql as isql
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.dispatch_credit_sql import pick_so_credit_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.tests import support

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_ORDER_BILL = "ROW:91|111|W1|P07|3|60\n"
_ORDER_NONE = "ROW:92|112|W1||0|0\n"
_ORDER_SHIP = "ROW:93|113|W1|P03|3|60\n"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: dict[str, list]) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers[route].pop(0)
        if isinstance(got, Exception):
            raise got
        return got


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _run(client: _Replay, sql: _Sql, fn=m.run_mixed) -> str | None:
    operator = SimpleNamespace(acc="802", year="2026", code="op001", password="pw")
    env = SimpleNamespace(client=client, operator=operator, year="2026", today="2026-12-14", bag={})
    run = sp._Run(env, _SPEC)
    with mock.patch.object(sp, "run_guarded", sql):
        try:
            return fn(run)
        finally:
            run.cleanup()


def _skip_f() -> list[tuple[str, list[str]]]:
    # f 分支的「发货后」订单挑不到
    return [("m.ID NOT IN", [""] * 8), ("dbo.SO_SOMain", [""] * 8)]


class MixedTests(unittest.TestCase):
    def test_e_pass_head_follows_newest_dispatch(self) -> None:
        # e1：没协议先生、开票后后生 → 发票 bcredit=1、协议 P07、立账日 = 发票日期 + 3；e2：反过来 → bcredit=0、协议和三列为空
        client = _Replay({
            _GEN: [_ok(id=11), _ok(id=12), _ok(id=501), _ok(id=13), _ok(id=14), _ok(id=502)],
            _VERIFY: [_ok() for _ in range(8)],
            _DELETE: [_ok() for _ in range(6)],
        })
        sql = _Sql([
            ("ISNULL(a.iLZYJ, -1) = 1", [_ORDER_BILL, _ORDER_BILL]),
            ("= N''\n", [_ORDER_NONE]),
            ("WHERE h.SBVID = 501;", ["ROW:1|P07|2026-12-17|60|2027-02-15\n"]),
            ("WHERE h.SBVID = 502;", ["ROW:0||||\n"]),
            ("AS v\nFROM dbo.DispatchLists", ["ROW:71\n", "ROW:72\n", "ROW:73\n", "ROW:74\n"]),
            *_skip_f(),
        ])
        done = _run(client, sql)
        self.assertIsNotNone(done)
        self.assertIn("e1", done)
        self.assertIn("f 重复立账：跳过", done)
        gens = [fields for route, fields in client.calls if route == _GEN]
        invoice = gens[2]
        self.assertEqual(invoice["type"], "sale_invoice")
        # 请求顺序故意是先生的在前，表头仍要取 DLID 最大（后生）的那张的协议
        self.assertEqual([item["id"] for item in invoice["sources"]], [11, 12])

    def test_head_taken_from_first_source_fails(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=11), _ok(id=12), _ok(id=501)],
            _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_ok() for _ in range(3)],
        })
        sql = _Sql([
            ("ISNULL(a.iLZYJ, -1) = 1", [_ORDER_BILL]),
            ("= N''\n", [_ORDER_NONE]),
            ("WHERE h.SBVID = 501;", ["ROW:0||||\n"]),  # 表头照第一张（没协议）抄了
            ("AS v\nFROM dbo.DispatchLists", ["ROW:71\n", "ROW:72\n"]),
        ])
        with self.assertRaises(sp._Fail) as ctx:
            _run(client, sql)
        self.assertIn("立账字段期望", str(ctx.exception))
        deletes = [fields["type"] for route, fields in client.calls if route == _DELETE]
        self.assertEqual(deletes, ["sale_invoice", "dispatch", "dispatch"])

    def test_f_must_be_refused_as_double_credit(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=21), _ok(id=22), U8CoError(409, "state_mismatch", "重复立账：来源发货单（DLID 21）已经立账")],
            _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_ok() for _ in range(2)],
        })
        done = _run(client, self._f_sql(), m._run_f)
        self.assertIn("409 state_mismatch「重复立账」", done)

    def test_f_refused_for_another_reason_fails(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=21), _ok(id=22), U8CoError(400, "bad_request", "参照的发货单开出的发票立账结果冲突")],
            _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_ok() for _ in range(2)],
        })
        with self.assertRaises(sp._Fail) as ctx:
            _run(client, self._f_sql(), m._run_f)
        self.assertIn("重复立账", str(ctx.exception))

    def test_f_generated_anyway_fails_and_deletes_invoice(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=21), _ok(id=22), _ok(id=777)],
            _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_ok() for _ in range(3)],
        })
        with self.assertRaises(sp._Fail):
            _run(client, self._f_sql(), m._run_f)
        deletes = [fields for route, fields in client.calls if route == _DELETE]
        self.assertEqual([item["type"] for item in deletes], ["sale_invoice", "dispatch", "dispatch"])
        self.assertEqual(deletes[0]["id"], 777)

    @staticmethod
    def _f_sql() -> _Sql:
        return _Sql([
            ("ISNULL(a.iLZYJ, -1) = 1", [_ORDER_BILL]),
            ("dblZQNum, 0) > 0", [_ORDER_SHIP]),
            ("AS v\nFROM dbo.DispatchLists", ["ROW:81\n", "ROW:82\n"]),
        ])

    def test_not_found_pair_is_skipped_not_failed(self) -> None:
        sql = _Sql([("dbo.SO_SOMain", [""] * 8)])
        self.assertIsNone(_run(_Replay({}), sql))


class PickerTests(unittest.TestCase):
    def test_pair_picker_is_same_party_and_skips(self) -> None:
        sql = pick_so_credit_sql("none", "100", ("7", "8"))
        self.assertIn("a0.ID = 100", sql)
        self.assertIn("a0.cCusCode = m.cCusCode", sql)
        self.assertIn("cCusRegCode", sql)
        self.assertIn("m.ID NOT IN (7, 8)", sql)
        self.assertIn("m.ID <> 100", sql)
        with self.assertRaises(ValueError):
            pick_so_credit_sql("none", "1; DROP", ())


class PlainParityTests(unittest.TestCase):
    """e2e 挑单的「纯天数协议」与桥 SaleCredit.PlainZero 是同一个判法：同样十列、都必须等于 0，NULL 不算纯（桥 409 拒绝）。"""

    def test_same_columns_as_the_bridge(self) -> None:
        src = (Path(__file__).resolve().parents[2] / "bridge" / "src" / "SaleCredit.cs").read_text(encoding="utf-8")
        block = re.search(r"PlainZero = new string\[\] \{(.*?)\};", src, re.S)
        self.assertIsNotNone(block)
        bridge = tuple(re.findall(r'"(\w+)"', block.group(1)))
        self.assertEqual(bridge, isql.PLAIN_ZERO_COLUMNS)

    def test_null_is_not_plain_in_the_picker(self) -> None:
        for name in isql.PLAIN_ZERO_COLUMNS:
            self.assertIn(f"a.{name} = 0", isql.PLAIN_TERMS)
            self.assertNotIn(f"ISNULL(a.{name}", isql.PLAIN_TERMS)

    def test_picker_wants_an_out_with_remaining_quantity(self) -> None:
        for query in (isql.pick_dispatch_credit_sql("2026-12-14"), isql.pick_invoice_credit_sql(), isql.pick_no_plan_sql()):
            self.assertIn("r.iQuantity - ISNULL(r.fSettleQty, 0) >= 1", query)


if __name__ == "__main__":
    unittest.main()
