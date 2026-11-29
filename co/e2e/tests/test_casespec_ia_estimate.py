"""存货核算暂估成本录入（ia_estimate）的登记、分片、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ia_estimate as ie
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.ia_estimate_sql import estimate_samples, estimate_state_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import bind_tags, conflicts
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("ia-estimate-cost-cycle", "ia-estimate-cost-refused")
_ROUTE = "/v1/ia/estimate_cost"
_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_REF = "77|7.1000000000|71.0000|10.0000000000"
_S0 = "7.1000000000|7.1000000000|71.0000|71.0000|9.2300|80.2300|71.0000|80.2300|9.2300|7.100000|8.023000"
_S1 = "7.1100000000|7.1100000000|71.1000|71.1000|9.2400|80.3400|71.1000|80.3400|9.2400|7.110000|8.034000"
_DRY = {"ok": True, "dry_run": True, "mode": "rollback"}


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
        return ie.IA_ESTIMATE_OPS[op](_env(client), _SPEC, _STEP)


def _err(status: int, code: str) -> U8CoError:
    return U8CoError(status, code, "拒绝")


def _made(cost: float, amount: float, old_cost: float, old_amount: float) -> dict:
    one = {"inbound_line": 77, "unit_cost": cost, "amount": amount, "previous": {"unit_cost": old_cost, "amount": old_amount}}
    return {"ok": True, "lines": [one]}


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops(self) -> None:
        cases = ie.ia_estimate_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(spec.requires_login and spec.optional and spec.routes == (_ROUTE,))
            self.assertTrue(ops_run.has_op(spec.steps[-1].sql_name))

    def test_in_seed_lane_before_the_tail(self) -> None:
        path = Path(__file__).resolve().parents[1] / "shards.json"
        # 私有分片表；公开树里没有。
        if not path.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(path.read_text(encoding="utf-8"))
        seed = shards["lanes"]["seed"]
        for name in _NAMES:
            self.assertEqual(seed.count(name), 1, name)
            self.assertLess(seed.index(name), seed.index(shards["tail"]["seed"][0]), name)

    def test_tags_keep_ia_writers_apart(self) -> None:
        cases = {spec.name: spec for spec in build_cases({})}

        def clash(left: str, right: str) -> bool:
            a, b = cases[left], cases[right]
            return conflicts(bind_tags(a, {}), bind_tags(b, {}), a.exclusive, b.exclusive)

        self.assertTrue(clash("ia-estimate-cost-cycle", "ia-voucher-post-cycle"))
        self.assertFalse(clash("ia-estimate-cost-refused", "ia-estimate-cost-cycle"))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in estimate_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        self.assertIn("a.AutoID = 77", estimate_state_sql(77))
        with self.assertRaises(ValueError):
            estimate_state_sql("1; drop")  # type: ignore[arg-type]


class CycleTests(unittest.TestCase):
    def _sql(self, *states: str) -> _Sql:
        return _Sql([("a.faCost = a.iUnitCost", _rows(_REF)), ("a.AutoID = 77", _rows(*states))])

    def test_cycle_passes(self) -> None:
        client = _Replay([_DRY, _err(409, "state_mismatch"), _made(7.11, 71.1, 7.1, 71.0), _made(7.1, 71.0, 7.11, 71.1)])
        status, detail = _run("ia_estimate_cycle", client, self._sql(_S0, _S0, _S0, _S1, _S0))
        self.assertEqual(status, "PASS", detail)
        dry, bad, write, undo = (fields for _route, fields in client.calls)
        self.assertTrue(dry["dry_run"] and bad["dry_run"] and "dry_run" not in write)
        self.assertEqual(write["lines"], [{"inbound_line": 77, "unit_cost": "7.11"}])
        self.assertEqual(write["expect"], [{"inbound_line": 77, "unit_cost": "7.1", "amount": "71"}])
        self.assertEqual(undo["lines"], [{"inbound_line": 77, "unit_cost": "7.1", "amount": "71"}])
        self.assertEqual(undo["expect"], [{"inbound_line": 77, "unit_cost": "7.11", "amount": "71.1"}])

    def test_dry_run_must_not_change_the_line(self) -> None:
        client = _Replay([_DRY])
        status, detail = _run("ia_estimate_cycle", client, self._sql(_S0, _S1))
        self.assertEqual(status, "FAIL")
        self.assertIn("预演", detail)

    def test_wrong_amount_fails_and_restores(self) -> None:
        client = _Replay([_DRY, _err(409, "state_mismatch"), _made(7.11, 71.1, 7.1, 71.0), _made(7.1, 71.0, 7.11, 71.1)])
        wrong = _S1.replace("71.1000|71.1000", "71.0000|71.0000", 1)
        status, detail = _run("ia_estimate_cycle", client, self._sql(_S0, _S0, _S0, wrong))
        self.assertEqual(status, "FAIL")
        self.assertEqual(len(client.calls), 4)  # 失败后仍按 previous 恢复

    def test_restore_must_match_the_start(self) -> None:
        client = _Replay([_DRY, _err(409, "state_mismatch"), _made(7.11, 71.1, 7.1, 71.0), _made(7.1, 71.0, 7.11, 71.1)])
        status, detail = _run("ia_estimate_cycle", client, self._sql(_S0, _S0, _S0, _S1, _S1))
        self.assertEqual(status, "FAIL")
        self.assertIn("恢复", detail)

    def test_no_line_and_tier2_are_na(self) -> None:
        sql = _Sql([("a.faCost = a.iUnitCost", [""])])
        self.assertEqual(_run("ia_estimate_cycle", _Replay([]), sql)[0], "N/A")
        client = _Replay([_err(403, "test_account_only")])
        self.assertEqual(_run("ia_estimate_cycle", client, self._sql(_S0))[0], "N/A")

    def test_unrecoverable_line_is_na(self) -> None:
        stop = U8CoError(409, "state_mismatch", "入库单行 77 当前的暂估单价无法保证按原值恢复")
        client = _Replay([_DRY, _err(409, "state_mismatch"), stop])
        status, detail = _run("ia_estimate_cycle", client, self._sql(_S0, _S0, _S0))
        self.assertEqual(status, "N/A", detail)


class RefusedTests(unittest.TestCase):
    def test_refused_passes(self) -> None:
        answers = [_err(400, "bad_request")] * len(ie._BAD) + [_err(409, "state_mismatch")] * 2 + [_err(404, "not_found")]
        sql = _Sql([("<> N''", _rows("5")), ("> 0\nORDER", _rows("6")), ("MAX(a.AutoID)", _rows("999"))])
        status, detail = _run("ia_estimate_refused", _Replay(answers), sql)
        self.assertEqual(status, "PASS", detail)

    def test_wrong_status_fails(self) -> None:
        client = _Replay([_err(400, "bad_request")] * len(ie._BAD) + [_err(404, "not_found")])
        sql = _Sql([("<> N''", _rows("5"))])
        status, detail = _run("ia_estimate_refused", client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("已记账的行", detail)

    def test_tier2_marks_the_gate_part_na(self) -> None:
        client = _Replay([_err(400, "bad_request")] * len(ie._BAD) + [_err(403, "feature_disabled")])
        status, detail = _run("ia_estimate_refused", client, _Sql([("<> N''", _rows("5"))]))
        self.assertEqual(status, "PASS")
        self.assertIn("N/A", detail)
