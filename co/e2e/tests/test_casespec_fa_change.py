"""固定资产变动单新增（fa_change）的登记、分片、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import fa_change as fc
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.fa_change_sql import fa_change_samples, fa_change_state_sql, fa_change_voucher_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import bind_tags, conflicts
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = (
    "fa-change-cycle", "fa-change-impairment", "fa-change-unsupported", "fa-change-new-card-refuse", "fa-change-refused",
    "fa-change-period-closed",
)
_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_DRY = {"ok": True, "dry_run": True, "mode": "validate", "warnings": ["validate_only"]}
_STATE = "9|2026-09-01|0|8"
_REF = "00001|A900001|584|1000.0000|1001"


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
    """按 SQL 里的特征串依次回答（每个键一个队列），没有匹配就报错。"""

    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        self.answers = [(key, list(rows)) for key, rows in answers]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _rows(*values: str) -> list[str]:
    return [f"ROW:{value}\n" for value in values]


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="803", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})


def _run(op: str, client: _Replay, sql: _Sql) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return fc.FA_CHANGE_OPS[op](_env(client), _SPEC, _STEP)


def _err(status: int, code: str) -> U8CoError:
    return U8CoError(status, code, "拒绝")


def _made(kind: int, version: int) -> dict:
    return {"ok": True, "card": "00001", "asset_no": "A900001", "change_no": "00024", "change_type": kind, "period": 9, "version": version}


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops(self) -> None:
        cases = fc.fa_change_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(spec.requires_login and spec.optional and spec.routes == ("/v1/fa/changes/create",))
            self.assertTrue(ops_run.has_op(spec.steps[-1].sql_name))

    def test_in_shards(self) -> None:
        shards = Path(__file__).resolve().parents[1] / "shards.json"
        # 私有分片表；公开树里没有。
        if not shards.is_file():
            self.skipTest("没有私有 shards.json")
        text = shards.read_text(encoding="utf-8")
        self.assertEqual(sorted(name for name in _NAMES if f'"{name}"' not in text), [])
        json.loads(text)

    def test_tags_keep_card_writers_apart(self) -> None:
        cases = {spec.name: spec for spec in build_cases({})}

        def clash(left: str, right: str) -> bool:
            a, b = cases[left], cases[right]
            return conflicts(bind_tags(a, {}), bind_tags(b, {}), a.exclusive, b.exclusive)

        self.assertTrue(clash("fa-change-cycle", "fa-change-impairment"))
        self.assertTrue(clash("fa-change-cycle", "fa-card-cycle"))
        self.assertTrue(clash("fa-change-new-card-refuse", "archive-read-fa-card"))
        self.assertTrue(clash("fa-change-cycle", "report-fa-changes"))
        self.assertFalse(clash("fa-change-refused", "fa-change-cycle"))
        self.assertFalse(clash("fa-change-unsupported", "fa-change-cycle"))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in fa_change_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("v.sNum = N'00024'", fa_change_voucher_sql("00001", "00024"))
        self.assertIn("c.sCardNum = N'00001'", fa_change_state_sql("00001"))
        for call in (lambda: fa_change_state_sql("9'--"), lambda: fa_change_voucher_sql("1", "a b")):
            with self.assertRaises(ValueError):
                call()


class CycleTests(unittest.TestCase):
    def _sql(self, *states: str) -> _Sql:
        return _Sql([
            ("iLastPeriod", _rows(_STATE)),
            ("COUNT(DISTINCT c2.sCardNum)", _rows(_REF)),
            ("COUNT(*) FROM dbo.fa_Vouchers", _rows(*states)),
            ("v.sNum = N'", _rows("1|9|585|584")),
        ])

    def test_cycle_passes(self) -> None:
        client = _Replay({"/v1/fa/changes/create": [_DRY, _made(1, 585), _made(2, 586)]})
        sql = self._sql("1|0|584|1000.0000|1001", "1|0|584|1000.0000|1001", "2|1|585|1000.0100|1001", "3|2|586|1000.0000|1001")
        status, detail = _run("fa_change_cycle", client, sql)
        self.assertEqual(status, "PASS", detail)
        dry, first, second = (fields for _route, fields in client.calls)
        self.assertTrue(dry["dry_run"] and "dry_run" not in first)
        self.assertEqual((dry["asset_no"], "card" in dry), ("A900001", False))  # 预演按资产编号、真做按卡片编号
        self.assertEqual((first["card"], first["change_type"], first["value"], first["date"]), ("00001", 1, "0.01", "2026-09-01"))
        self.assertEqual((second["card"], second["change_type"], second["value"]), ("00001", 2, "0.01"))

    def test_wrong_value_fails(self) -> None:
        client = _Replay({"/v1/fa/changes/create": [_DRY, _made(1, 585)]})
        sql = self._sql("1|0|584|1000.0000|1001", "1|0|584|1000.0000|1001", "2|1|585|1000.0000|1001")
        status, detail = _run("fa_change_cycle", client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("原值应为 1000.0100", detail)

    def test_dry_run_must_not_change_the_card(self) -> None:
        client = _Replay({"/v1/fa/changes/create": [_DRY]})
        status, detail = _run("fa_change_cycle", client, self._sql("1|0|584|1000.0000|1001", "2|1|585|1000.0100|1001"))
        self.assertEqual(status, "FAIL")
        self.assertIn("预演之后", detail)

    def test_no_reference_card_is_na(self) -> None:
        client = _Replay({})
        sql = _Sql([("iLastPeriod", _rows(_STATE)), ("COUNT(DISTINCT c2.sCardNum)", [""])])
        self.assertEqual(_run("fa_change_cycle", client, sql)[0], "N/A")
        self.assertEqual(client.calls, [])

    def test_impairment_passes(self) -> None:
        client = _Replay({"/v1/fa/changes/create": [_DRY, _made(11, 585)]})
        sql = self._sql("1|0|584|1000.0000|1001", "1|0|584|1000.0000|1001", "2|1|585|1000.0000|1001")
        sql.answers[3] = ("v.sNum = N'", ["ROW:11|9|585|584\n"])
        status, detail = _run("fa_change_impair", client, sql)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(client.calls[1][1]["change_type"], 11)
        self.assertEqual(client.calls[1][1]["value"], "0.01")

    def test_impairment_na_without_reference_card(self) -> None:
        client = _Replay({})
        sql = _Sql([("iLastPeriod", _rows(_STATE)), ("COUNT(DISTINCT c2.sCardNum)", [""])])
        self.assertEqual(_run("fa_change_impair", client, sql)[0], "N/A")
        self.assertEqual(client.calls, [])


class MoreTests(unittest.TestCase):
    def test_refused(self) -> None:
        bad = _err(400, "bad_request")
        client = _Replay({"/v1/fa/changes/create": [bad] * len(fc._BAD) + [_err(404, "not_found")]})
        status, detail = _run("fa_change_refused", client, _Sql([("iLastPeriod", _rows(_STATE))]))
        self.assertEqual(status, "PASS", detail)
        self.assertTrue(all(fields.get("dry_run") is True for _route, fields in client.calls))
        client = _Replay({"/v1/fa/changes/create": [bad] * 4 + [_DRY] + [bad] * (len(fc._BAD) - 5)})
        status, detail = _run("fa_change_refused", client, _Sql([]))
        self.assertEqual(status, "FAIL")
        self.assertIn("非部门转移给 depts 200", detail)

    def test_period_closed(self) -> None:
        client = _Replay({"/v1/fa/changes/create": [_err(409, "period_closed")]})
        status, detail = _run("fa_change_closed", client, _Sql([("iLastPeriod", _rows("9|2026-09-01|1|8"))]))
        self.assertEqual(status, "PASS", detail)
        client = _Replay({})
        self.assertEqual(_run("fa_change_closed", client, _Sql([("iLastPeriod", _rows(_STATE))]))[0], "N/A")
        self.assertEqual(client.calls, [])

    def test_unsupported_types(self) -> None:
        client = _Replay({"/v1/fa/changes/create": [_err(409, "state_mismatch")] * len(fc._UNSUPPORTED)})
        status, detail = _run("fa_change_unsupported", client, _Sql([]))
        self.assertEqual(status, "FAIL", detail)  # _err 的消息没有「客户端」
        client = _Replay({"/v1/fa/changes/create": [U8CoError(409, "state_mismatch", "请在 U8 客户端操作")] * len(fc._UNSUPPORTED)})
        status, detail = _run("fa_change_unsupported", client, _Sql([]))
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([f["change_type"] for _r, f in client.calls], list(fc._UNSUPPORTED))
        self.assertTrue(all(f["dry_run"] is True for _r, f in client.calls))
        refused = [U8CoError(409, "state_mismatch", "请在 U8 客户端操作")] * (len(fc._UNSUPPORTED) - 1)
        client = _Replay({"/v1/fa/changes/create": [_DRY] + refused})
        self.assertEqual(_run("fa_change_unsupported", client, _Sql([]))[0], "FAIL")


if __name__ == "__main__":
    unittest.main()
