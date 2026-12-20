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
from co.e2e.casespec.sale_out_joint_update_sql import closed_month_sql
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.casespec.tax_fix_sql import LINE_COLS, tax_fix_samples, tf_closed_pick_sql, tf_lines_sql, tf_state_sql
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


def _env(client: object, year: str = "2026") -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year=year, code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year=year, today="2026-10-03", bag={})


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


def _run_closed(client: _Replay, sql: _Sql, year: str = "2026") -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.voucher_tax_fix_closed(_env(client, year=year), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_tags_and_coverage(self) -> None:
        cases = m.tax_fix_cases()
        self.assertEqual([spec.name for spec in cases], ["voucher-tax-fix", "voucher-tax-fix-closed"])
        names = list(known_names())
        for spec in cases:
            self.assertEqual(names.count(spec.name), 1, spec.name)
            self.assertTrue(spec.requires_login, spec.name)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name), spec.name)
            self.assertIn(_FIX, spec.routes, spec.name)
        self.assertIn("new:sale_invoice", cases[0].tags)
        self.assertIn("stock", auto_tags(cases[0]))
        self.assertEqual(cases[1].routes, (_FIX,))
        self.assertIn("w:sale_invoice", cases[1].tags)
        for path in ("co/bridge/src/VoucherTaxFix.cs", "co/bridge/src/VoucherTaxFixSql.cs",
                     "co/bridge/src/SalePeriodGate.cs",
                     "api/u8co_api/co_models_tax_fix.py", "co/client/u8co_tax_fix.py"):
            picked = select_changed([path], names)
            self.assertIn("voucher-tax-fix", picked, path)
            self.assertIn("voucher-tax-fix-closed", picked, path)

    def test_pinned_on_ref_and_every_prod_lane(self) -> None:
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        for name in ("voucher-tax-fix", "voucher-tax-fix-closed"):
            self.assertIn(name, shards["lanes"]["ref"], name)
            self.assertIn(name, shards["lane_classes"]["prod"]["everywhere"], name)
            for lane in ("seed", "prod1", "prod2", "prod3"):
                self.assertNotIn(name, shards["lanes"][lane], (name, lane))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in tax_fix_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertEqual(len(LINE_COLS), len(_L1.split("|")))
        self.assertIn("b.SBVID = 7 ORDER BY b.AutoID", tf_lines_sql("7"))
        self.assertIn("h.SBVID = 7", tf_state_sql("7"))
        self.assertIn("YEAR(h.dDate) = 2026 AND MONTH(h.dDate) = 2", tf_closed_pick_sql("2026", "2"))
        self.assertIn("ISNULL(h.iExchRate, 0) = 1", tf_closed_pick_sql("2026", "2"))
        self.assertIn("ISNULL(b.iNatSum, 0) >= 0.01", tf_closed_pick_sql("2026", "2"))
        self.assertIn("SELECT TOP (12) N'ROW:'", closed_month_sql("bflag_SA", limit=12))
        self.assertIn("ORDER BY m.iyear ASC, m.iperiod ASC", closed_month_sql("bflag_SA", limit=3, order="ASC"))
        for call in (
            lambda: tf_lines_sql("0"),
            lambda: tf_state_sql("7 OR 1=1"),
            lambda: tf_closed_pick_sql("2026", "13"),
            lambda: tf_closed_pick_sql("2026", "0"),
            lambda: closed_month_sql("bflag_SA", limit=0),
            lambda: closed_month_sql("bflag_SA", limit=13),
            lambda: closed_month_sql("bflag_SA", limit=True),  # type: ignore[arg-type]
            lambda: closed_month_sql("bflag_SA", order="RANDOM"),
        ):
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


class ClosedPeriodFlowTests(unittest.TestCase):
    def test_dry_and_real_refused_with_period_closed(self) -> None:
        err = U8CoError(409, "period_closed", "发票日期所在月份销售管理已结账", "id")
        client = _Replay({_FIX: [err, err]})
        sql = _Sql([
            ("SELECT TOP (12) N'ROW:'", ["ROW:2026|2\n"]),
            ("FROM dbo.SaleBillVouch AS h", ["ROW:77|2026-02-18\n"]),
            ("dbo.SaleBillVouchs AS b WHERE", [_rows(_L1)] * 3),
        ])
        status, detail = _run_closed(client, sql)
        self.assertEqual(status, "PASS", detail)
        fixes = _fixes(client)
        self.assertEqual(len(fixes), 2)
        self.assertIs(fixes[0]["dry_run"], True)
        self.assertNotIn("dry_run", fixes[1])
        self.assertEqual((fixes[0]["id"], fixes[0]["date"], fixes[0]["year"]), (77, "2026-02-18", "2026"))
        self.assertEqual((fixes[1]["id"], fixes[1]["date"], fixes[1]["year"]), (77, "2026-02-18", "2026"))
        self.assertEqual(fixes[0]["lines"], [{"id": 31, "imoney": 0.89, "expect": {"imoney": 0.88}}])
        self.assertEqual(fixes[1]["lines"], fixes[0]["lines"])

    def test_searches_closed_periods_newest_first_and_keeps_lane_year(self) -> None:
        err = U8CoError(409, "period_closed", "发票日期所在月份销售管理已结账", "id")
        client = _Replay({_FIX: [err, err]})
        seen: list[str] = []

        class _TrackSql(_Sql):
            def __call__(self, env: object, query: str, label: str) -> str:
                seen.append(query)
                return super().__call__(env, query, label)

        # 2026-02 没有合适发票、2026-01 挑到后发现本币价税合计为 0 无合法移动，继续退回 2025-12 命中发票 88。
        bad_nat = "41|1.0000000000|100.00|50.00|50.00|0.00|0.00|0.00|50.0000000000|100.0000000000|50.0000000000|100.0000000000"
        sql = _TrackSql([
            ("SELECT TOP (12) N'ROW:'", ["ROW:2026|2\nROW:2026|1\nROW:2025|12\n"]),
            ("YEAR(h.dDate) = 2026 AND MONTH(h.dDate) = 2", [""]),
            ("YEAR(h.dDate) = 2026 AND MONTH(h.dDate) = 1", ["ROW:81|2026-01-12\n"]),
            ("YEAR(h.dDate) = 2025 AND MONTH(h.dDate) = 12", ["ROW:88|2025-12-18\n"]),
            ("b.SBVID = 81 ORDER BY", [_rows(bad_nat)]),
            ("b.SBVID = 88 ORDER BY", [_rows(_L1)] * 3),
        ])
        status, detail = _run_closed(client, sql, year="2024")
        self.assertEqual(status, "PASS", detail)
        picks = [q for q in seen if "FROM dbo.SaleBillVouch AS h" in q]
        self.assertEqual(len(picks), 3)
        self.assertIn("YEAR(h.dDate) = 2026 AND MONTH(h.dDate) = 2", picks[0])
        self.assertIn("YEAR(h.dDate) = 2026 AND MONTH(h.dDate) = 1", picks[1])
        self.assertIn("YEAR(h.dDate) = 2025 AND MONTH(h.dDate) = 12", picks[2])
        fixes = _fixes(client)
        self.assertEqual(len(fixes), 2)
        for call in fixes:
            self.assertEqual(call["id"], 88)
            self.assertEqual(call["date"], "2025-12-18")
            self.assertEqual(call["year"], "2024")

    def test_shift_line_respects_rate_one_nat_range(self) -> None:
        # 汇率 1 下本币价税合计 99.99、原币 100.00、无税 99.99、税 0.01：+0.01 会超本币合计，应改选 -0.01（99.98）。
        tight = "51|1.0000000000|100.00|99.99|0.01|99.99|99.99|0.00|99.9900000000|100.0000000000|99.9900000000|100.0000000000"
        row = dict(zip(LINE_COLS, tight.split("|")))
        self.assertEqual(m._shift_line([row]), (51, m.Decimal("99.99"), m.Decimal("99.98")))
        zero_nat = "52|1.0000000000|100.00|50.00|50.00|0.00|0.00|0.00|50.0000000000|100.0000000000|50.0000000000|100.0000000000"
        self.assertIsNone(m._shift_line([dict(zip(LINE_COLS, zero_nat.split("|")))]))
        # 无税金额已到上限 1000000000000：+0.01 超出客户端与桥的金额上限，应改选 -0.01。
        cap = "53|1.0000000000|1130000000000.00|1000000000000.00|130000000000.00|1130000000000.00|1000000000000.00|130000000000.00|1.0|1.0|1.0|1.0"
        self.assertEqual(
            m._shift_line([dict(zip(LINE_COLS, cap.split("|")))]),
            (53, m.Decimal("1000000000000.00"), m.Decimal("999999999999.99")),
        )
        # 当前无税金额已超上限的行跳过，选下一行合法的。
        over = "54|1.0000000000|1130000000000.00|1000000000000.01|129999999999.99|1130000000000.00|1000000000000.01|129999999999.99|1.0|1.0|1.0|1.0"
        rows = [dict(zip(LINE_COLS, over.split("|"))), dict(zip(LINE_COLS, tight.split("|")))]
        self.assertEqual(m._shift_line(rows), (51, m.Decimal("99.99"), m.Decimal("99.98")))

    def test_dry_run_cross_month_fails_without_real_call(self) -> None:
        client = _Replay({_FIX: [U8CoError(409, "cross_month", "登录日期与单据日期不在同一个月")]})
        sql = _Sql([
            ("SELECT TOP (12) N'ROW:'", ["ROW:2026|2\n"]),
            ("FROM dbo.SaleBillVouch AS h", ["ROW:77|2026-02-26\n"]),
            ("dbo.SaleBillVouchs AS b WHERE", [_rows(_L1)] * 2),
        ])
        status, detail = _run_closed(client, sql)
        self.assertEqual(status, "FAIL", detail)
        self.assertIn("cross_month", detail)
        self.assertEqual(len(_fixes(client)), 1)

    def test_dry_run_ok_fails_not_na(self) -> None:
        client = _Replay({_FIX: [_ok(dry_run=True, mode="validate", detail={"changed": True, "lines": _lines(0.89)})]})
        sql = _Sql([
            ("SELECT TOP (12) N'ROW:'", ["ROW:2026|2\n"]),
            ("FROM dbo.SaleBillVouch AS h", ["ROW:77|2026-02-18\n"]),
            ("dbo.SaleBillVouchs AS b WHERE", [_rows(_L1)]),
        ])
        status, detail = _run_closed(client, sql)
        self.assertEqual(status, "FAIL", detail)
        self.assertIn("period_closed", detail)

    def test_no_closed_month_is_na(self) -> None:
        client = _Replay({})
        status, detail = _run_closed(client, _Sql([("SELECT TOP (12) N'ROW:'", [""])]))
        self.assertEqual(status, "N/A", detail)
        self.assertEqual(client.calls, [])

    def test_no_eligible_invoice_is_na(self) -> None:
        client = _Replay({})
        sql = _Sql([
            ("SELECT TOP (12) N'ROW:'", ["ROW:2026|2\nROW:2026|1\n"]),
            ("FROM dbo.SaleBillVouch AS h", ["", ""]),
        ])
        status, detail = _run_closed(client, sql)
        self.assertEqual(status, "N/A", detail)
        self.assertEqual(client.calls, [])

    def test_wrong_code_fails(self) -> None:
        client = _Replay({_FIX: [U8CoError(409, "state_mismatch", "发票已应收审核")]})
        sql = _Sql([
            ("SELECT TOP (12) N'ROW:'", ["ROW:2026|2\n"]),
            ("FROM dbo.SaleBillVouch AS h", ["ROW:77|2026-02-18\n"]),
            ("dbo.SaleBillVouchs AS b WHERE", [_rows(_L1)]),
        ])
        status, detail = _run_closed(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("period_closed", detail)


if __name__ == "__main__":
    unittest.main()
