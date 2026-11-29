"""固定资产变动单各类型用例（fa_change_types）的登记、分片、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import fa_change_types as ft
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.fa_change_sql import fa_change_ref_sql
from co.e2e.casespec.fa_change_types_sql import (
    fa_change_column_sql,
    fa_change_content_sql,
    fa_change_pick_sql,
    fa_change_types_samples,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import bind_tags, conflicts
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("fa-change-types", "fa-change-types-amount")
_ROUTE = "/v1/fa/changes/create"
_STATE = "9|2026-09-01|0|8"
_DRY = {"ok": True, "dry_run": True, "mode": "validate", "warnings": ["validate_only"]}
_BEFORE = "1|0|10|1000.0000|1001"
_AFTER = "2|1|11|1000.0000|1001"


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


class _Sql:
    """按 SQL 里的特征串依次回答（每个键一个队列），没有匹配就报错。"""

    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]
        self.queries: list[str] = []

    def __call__(self, _env: object, query: str, _label: str) -> str:
        self.queries.append(query)
        for key, rows in self.answers:
            if key in query and rows:
                row = rows.pop(0)
                return f"ROW:{row}\n" if row else ""
        raise AssertionError("没有准备回答：" + query[:120])


def _run(op: str, client: _Replay, sql: _Sql) -> tuple[str, str]:
    operator = SimpleNamespace(acc="803", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})
    with mock.patch.object(sp, "run_guarded", sql):
        return ft.FA_CHANGE_TYPE_OPS[op](env, CaseSpec("s", "s"), Step("custom"))


def _same() -> U8CoError:
    return U8CoError(409, "state_mismatch", "变动后内容与变动前相同")


def _refusal() -> U8CoError:
    return U8CoError(409, "u8_rejected", "变动后内容不应和变动前内容相同!")


def _made(kind: int, card: str = "00001") -> dict:
    return {"ok": True, "card": card, "asset_no": "A900001", "change_no": "00007", "change_type": kind, "period": 9,
            "version": 11}


def _flow(kind: int, card: str = "00001") -> list:
    """一个类型成功时桥的应答次序。"""
    missing = [U8CoError(400, "bad_request", "不存在")] if kind in (4, 7, 10) else []
    if kind == 5:
        return missing + [_DRY, _made(kind, card)]  # 5 的同样值 U8 不拒绝，用例不再发
    again = _refusal() if kind == 9 else _same()
    return missing + [_DRY, _made(kind, card), again]


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops(self) -> None:
        cases = ft.fa_change_types_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(spec.requires_login and spec.optional and spec.routes == (_ROUTE,))
            self.assertTrue(ops_run.has_op(spec.steps[-1].sql_name))

    def test_in_shards(self) -> None:
        shards = Path(__file__).resolve().parents[1] / "shards.json"
        # 私有分片表；公开树里没有。
        if not shards.is_file():
            self.skipTest("没有私有 shards.json")
        text = shards.read_text(encoding="utf-8")
        self.assertEqual([name for name in _NAMES if f'"{name}"' not in text], [])

    def test_tags_keep_card_writers_apart(self) -> None:
        cases = {spec.name: spec for spec in build_cases({})}

        def clash(left: str, right: str) -> bool:
            a, b = cases[left], cases[right]
            return conflicts(bind_tags(a, {}), bind_tags(b, {}), a.exclusive, b.exclusive)

        for name in _NAMES:
            self.assertTrue(clash(name, "fa-change-cycle"), name)
            self.assertTrue(clash(name, "fa-card-cycle"), name)
            self.assertTrue(clash(name, "report-fa-changes"), name)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in fa_change_types_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        for call in (lambda: fa_change_column_sql("9'--", 4), lambda: fa_change_content_sql("1", "a b")):
            with self.assertRaises(ValueError):
                call()

    def test_amount_picks_read_real_accumulated(self) -> None:
        for kind in (5, 9):
            query = fa_change_pick_sql(kind)
            for part in ("dbo.fa_DeprList AS l", "dbo.fa_DeprTransactions AS t", "WHEN 12 THEN t.dblDeprT12",
                         "t.dblInputDeprTotal", "f.iVoucherType = 5"):
                self.assertIn(part, query, str(kind))
            self.assertNotIn("dblDecDeprT", query)
        self.assertIn("a.acc + 0.01 <", fa_change_pick_sql(5))
        self.assertIn("- a.acc", fa_change_pick_sql(9))

    def test_pick_skips_used_cards(self) -> None:
        self.assertNotIn("NOT IN (", fa_change_pick_sql(6))
        query = fa_change_pick_sql(6, ("00001", "00002"))
        self.assertIn("h.sCardNum NOT IN (N'00001', N'00002')", query)
        self.assertEqual(sql_block_reason(query), "")
        with self.assertRaises(ValueError):
            fa_change_pick_sql(6, ("9'--",))

    def test_pick_rules(self) -> None:
        for kind in (4, 5, 6, 7, 9, 10):
            query = fa_change_pick_sql(kind)
            for part in ("h.dDisposeDate IS NULL", "h.dInputDate < x.d", "COUNT(DISTINCT c2.sCardNum)", "dbo.fa_DeptScale AS z"):
                self.assertIn(part, query, str(kind))
        self.assertIn("s.sID <> N'0'", fa_change_pick_sql(4))
        self.assertIn("s.bNeedDepr = 1", fa_change_pick_sql(4))
        self.assertIn("m.bNeedWorkInfo", fa_change_pick_sql(7))
        for kind in (5, 7, 9):
            query = fa_change_pick_sql(kind)
            for part in ("st.bNeedDepr = 1", "w.bNeedDepr = 1", "w.bNeedWorkInfo = 0"):
                self.assertIn(part, query, str(kind))
        self.assertIn("DATEDIFF(month, 0,", fa_change_ref_sql())  # 当前期间按可写日期所在月的 1 日


class FlowTests(unittest.TestCase):
    def test_attribute_types_pass(self) -> None:
        values = {4: "1002", 6: "61", 7: "1", 10: "10"}
        cards = {4: "00001", 6: "00002", 7: "00003", 10: "00004"}
        picks = [f"{cards[kind]}|A900001|{values[kind]}" for kind in values]
        client = _Replay([answer for kind in values for answer in _flow(kind, cards[kind])])
        sql = _Sql([
            ("iLastPeriod", [_STATE] * 5),
            ("COUNT(DISTINCT c2.sCardNum)", picks),
            ("COUNT(*) FROM dbo.fa_Vouchers", [_BEFORE, _BEFORE, _AFTER] * 4),
            ("CONVERT(varchar(6), v.iVoucherType)", [f"{kind}|9|11|10" for kind in values]),
            ("SELECT TOP (1) N'ROW:' + ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(80), c.", list(values.values())),
        ])
        status, detail = _run("fa_change_types", client, sql)
        self.assertEqual(status, "PASS", detail)
        sent = [fields for _route, fields in client.calls if "dry_run" not in fields]
        self.assertEqual([(f["change_type"], f["value"], f["card"], f["date"]) for f in sent],
                         [(k, values[k], cards[k], "2026-09-01") for k in values])
        self.assertEqual([f["value"] for _r, f in client.calls if f["value"] == "E2E-NOPE"], ["E2E-NOPE"] * 3)
        self.assertIs(client.calls[-1][1]["dry_run"], True)
        picked = [query for query in sql.queries if "COUNT(DISTINCT c2.sCardNum)" in query]
        self.assertNotIn("h.sCardNum NOT IN", picked[0])
        self.assertIn("h.sCardNum NOT IN (N'00001', N'00002', N'00003')", picked[-1])

    def _amount_sql(self, content: str, salvage: str) -> _Sql:
        return _Sql([
            ("iLastPeriod", [_STATE] * 3),
            ("a.acc + 0.01", ["00001|A900001|1200.01"]),
            ("CROSS APPLY (SELECT CONVERT(decimal(18, 2)", ["00001|A900001|500.00"]),
            ("COUNT(*) FROM dbo.fa_Vouchers", [_BEFORE, _BEFORE, _AFTER] + [_BEFORE, _BEFORE, _AFTER, _AFTER]),
            ("CONVERT(varchar(6), v.iVoucherType)", ["5|9|11|10", "9|9|11|10"]),
            ("v.sBeforeVoucher", [content]),
            ("c.dblBV", [salvage]),
        ])

    def test_amount_types_pass(self) -> None:
        client = _Replay(_flow(5) + _flow(9))
        status, detail = _run("fa_change_types_amount", client, self._amount_sql("1200.00|1200.01", "500.0000"))
        self.assertEqual(status, "PASS", detail)
        # 9 的同值核对由 U8 做：预演之外发两次真请求；5 的同样值 U8 不拒绝，只发一次。
        self.assertEqual([f["change_type"] for _r, f in client.calls if "dry_run" not in f], [5, 9, 9])

    def test_wrong_content_or_column_fails(self) -> None:
        client = _Replay(_flow(5))
        status, detail = _run("fa_change_types_amount", client, self._amount_sql("1200.00|1200.00", "500.0000"))
        self.assertEqual(status, "FAIL")
        self.assertIn("变动单记的前后内容不对", detail)
        client = _Replay(_flow(5) + _flow(9))
        status, detail = _run("fa_change_types_amount", client, self._amount_sql("1200.00|1200.01", "0.0000"))
        self.assertEqual(status, "FAIL")
        self.assertIn("应为 500.00", detail)

    def _salvage_only(self) -> _Sql:
        sql = self._amount_sql("1200.00|1200.01", "500.0000")
        sql.answers[1] = ("a.acc + 0.01", [""])
        sql.answers[3] = ("COUNT(*) FROM dbo.fa_Vouchers", [_BEFORE, _BEFORE, _AFTER, _AFTER])
        sql.answers[4] = ("CONVERT(varchar(6), v.iVoucherType)", ["9|9|11|10"])
        return sql

    def test_same_value_must_be_refused(self) -> None:
        for again in (_made(9), _same()):
            client = _Replay([_DRY, _made(9), again])
            status, detail = _run("fa_change_types_amount", client, self._salvage_only())
            self.assertEqual(status, "FAIL")
            self.assertIn("再给同样的值应 409 u8_rejected", detail)

    def test_refusal_must_not_write(self) -> None:
        sql = self._salvage_only()
        sql.answers[3] = ("COUNT(*) FROM dbo.fa_Vouchers", [_BEFORE, _BEFORE, _AFTER, "3|2|12|1000.0000|1001"])
        status, detail = _run("fa_change_types_amount", _Replay(_flow(9)), sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("被 U8 拒绝之后", detail)

    def test_partial_and_no_cards(self) -> None:
        client = _Replay(_flow(9))
        status, detail = _run("fa_change_types_amount", client, self._salvage_only())
        self.assertEqual(status, "PASS", detail)
        self.assertIn("挑不到卡片没跑：类型 5", detail)
        client = _Replay([])
        none = _Sql([("iLastPeriod", [_STATE]), ("COUNT(DISTINCT c2.sCardNum)", ["", ""])])
        self.assertEqual(_run("fa_change_types_amount", client, none)[0], "N/A")
        self.assertEqual(client.calls, [])


if __name__ == "__main__":
    unittest.main()
