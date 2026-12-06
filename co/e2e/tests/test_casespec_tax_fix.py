"""销售发票行税额拆分修正（tax_fix）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec import tax_fix as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.casespec.tax_fix_sql import LINE_COLS, tax_fix_samples, tf_lines_sql, tf_state_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_FIX = "/v1/vouchers/tax_fix"
_PICK = "ROW:C1|ST|D1|P1|I1|W1\n"
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"
_L1 = "31|1.0000000000|1.00|0.88|0.12|1.00|0.88|0.12|0.8849560000|1.0000000000|0.8849560000|1.0000000000"
_L2 = "32|1.0000000000|1.00|0.88|0.12|1.00|0.88|0.12|0.8849560000|1.0000000000|0.8849560000|1.0000000000"
_L2_NEW = "32|1.0000000000|1.00|0.89|0.11|1.00|0.89|0.11|0.8849560000|1.0000000000|0.8849560000|1.0000000000"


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
        raise AssertionError("没有准备回答：" + query[:120])


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _lines(imoney: float, changed: bool = True) -> list[dict]:
    return [{"id": 32, "changed": changed, "before": {"imoney": 0.88}, "after": {"imoney": imoney}}]


def _client(delete: object = None, real: object = None) -> _Replay:
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        _VERIFY: [_ok() for _ in range(10)],
        _GEN: [_ok(id=2), _ok(id=3), _ok(id=4)],
        _FIX: [
            U8CoError(400, "bad_request", "无税金额超出范围", "lines.0.imoney"),
            _ok(dry_run=True, mode="validate", detail={"changed": True, "lines": _lines(0.89)}),
            real or _ok(changed=True, lines=_lines(0.89)),
            _ok(changed=False, lines=_lines(0.89, False)),
            U8CoError(409, "expect_mismatch", "发票行与 expect 不符"),
            U8CoError(409, "state_mismatch", "发票已应收审核"),
            _ok(changed=True, lines=_lines(0.88)),
        ],
        _DELETE: [delete or _ok(deleted=True), _ok(deleted=True), _ok(deleted=True), _ok(deleted=True)],
    })


def _rows(*lines: str) -> str:
    return "".join("ROW:" + line + "\n" for line in lines)


def _sql(after: str = _L2_NEW) -> _Sql:
    start, moved = _rows(_L1, _L2), _rows(_L1, after)
    return _Sql([
        ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
        ("MIN(d.iSOsID)", ["ROW:11\n", "ROW:11\n"]),
        ("MIN(x.iDLsID)", ["ROW:21\n", "ROW:22\n"]),
        ("dbo.SaleBillVouchs AS b WHERE", [start, start, start, moved, moved, moved, moved, start]),
        ("dbo.SaleBillVouch AS h WHERE", ["ROW:张三|张三|2\n", "ROW:张三||0\n"]),
    ])


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.voucher_tax_fix(_env(client), _SPEC, _STEP)


def _fixes(client: _Replay) -> list[dict]:
    return [fields for route, fields in client.calls if route == _FIX]


_TAIL = [
    ("verify", "sale_invoice", "unverify"), ("delete", "sale_invoice", ""),
    ("verify", "dispatch", "unverify"), ("delete", "dispatch", ""),
    ("verify", "dispatch", "unverify"), ("delete", "dispatch", ""),
    ("verify", "sale_order", "unverify"), ("delete", "sale_order", ""),
]


def _order(client: _Replay) -> list[tuple[str, str, str]]:
    return [(route.rsplit("/", 1)[1], fields["type"], fields.get("action", "")) for route, fields in client.calls]


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_tags_and_coverage(self) -> None:
        cases = m.tax_fix_cases()
        self.assertEqual([spec.name for spec in cases], ["voucher-tax-fix"])
        spec = cases[0]
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(spec.requires_login)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("new:sale_invoice", spec.tags)
        self.assertIn("stock", auto_tags(spec))
        self.assertIn(_FIX, spec.routes)
        names = list(known_names())
        for path in ("co/bridge/src/VoucherTaxFix.cs", "co/bridge/src/VoucherTaxFixSql.cs",
                     "api/u8co_api/co_models_tax_fix.py", "co/client/u8co_tax_fix.py"):
            self.assertIn("voucher-tax-fix", select_changed([path], names), path)

    def test_pinned_on_ref_and_every_prod_lane(self) -> None:
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        self.assertIn("voucher-tax-fix", shards["lanes"]["ref"])
        self.assertIn("voucher-tax-fix", shards["lane_classes"]["prod"]["everywhere"])
        for lane in ("seed", "prod1", "prod2", "prod3"):
            self.assertNotIn("voucher-tax-fix", shards["lanes"][lane], lane)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in tax_fix_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertEqual(len(LINE_COLS), len(_L1.split("|")))
        self.assertIn("b.SBVID = 7 ORDER BY b.AutoID", tf_lines_sql("7"))
        self.assertIn("h.SBVID = 7", tf_state_sql("7"))
        for call in (lambda: tf_lines_sql("0"), lambda: tf_state_sql("7 OR 1=1")):
            with self.assertRaises(ValueError):
                call()


class FlowTests(unittest.TestCase):
    def test_full_cycle_then_cleanup(self) -> None:
        client = _client()
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        fixes = _fixes(client)
        self.assertEqual(len(fixes), 7)
        self.assertEqual(fixes[0]["lines"], [{"id": 32, "imoney": 1.01, "expect": {"imoney": 0.88}}])
        self.assertIs(fixes[1]["dry_run"], True)
        self.assertEqual(fixes[2]["lines"], [{"id": 32, "imoney": 0.89, "expect": {"imoney": 0.88}}])
        self.assertEqual(fixes[3], fixes[2])
        self.assertEqual(fixes[4]["lines"], [{"id": 32, "imoney": 0.88, "expect": {"imoney": 0.88}}])
        self.assertEqual(fixes[5]["lines"], [{"id": 32, "imoney": 0.88, "expect": {"imoney": 0.89}}])
        self.assertEqual(fixes[6], fixes[5])
        gens = [fields for route, fields in client.calls if route == _GEN]
        self.assertEqual(gens[2]["sources"], [{"id": 2, "lines": [{"source_line_id": 21, "quantity": 1}]},
                                              {"id": 3, "lines": [{"source_line_id": 22, "quantity": 1}]}])
        actions = [fields.get("action") for route, fields in client.calls if route == _VERIFY]
        self.assertIn("arap_verify", actions)
        self.assertLess(actions.index("arap_verify"), actions.index("arap_unverify"))
        self.assertEqual(_order(client)[-8:], _TAIL)
        self.assertIn("已清理", detail)

    def test_delete_refused_leaves_chain(self) -> None:
        client = _client(delete=U8CoError(409, "state_mismatch", "发票复核后又弃复"))
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        self.assertIn("快照还原", detail)
        self.assertEqual(_order(client)[-1], ("delete", "sale_invoice", ""))

    def test_wrong_write_fails_and_cleans_up(self) -> None:
        bad = _L2_NEW.replace("|1.00|0.89|0.11|1.00|", "|1.01|0.89|0.11|1.00|")
        client = _client()
        status, detail = _run(client, _Sql([
            ("AS v\nFROM dbo.Warehouse AS w", [_PICK]),
            ("MIN(d.iSOsID)", ["ROW:11\n", "ROW:11\n"]),
            ("MIN(x.iDLsID)", ["ROW:21\n", "ROW:22\n"]),
            ("dbo.SaleBillVouchs AS b WHERE", [_rows(_L1, _L2)] * 3 + [_rows(_L1, bad)]),
        ]))
        self.assertEqual(status, "FAIL")
        self.assertIn("isum", detail)
        self.assertEqual(_order(client)[-8:], _TAIL)

    def test_missing_pick_is_na(self) -> None:
        client = _client()
        status, detail = _run(client, _Sql([("AS v\nFROM dbo.Warehouse AS w", [""])]))
        self.assertEqual(status, "N/A", detail)
        self.assertEqual(client.calls, [])


if __name__ == "__main__":
    unittest.main()
