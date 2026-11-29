"""固定资产变动单工作量用例（fa_change_work）的登记、分片、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import fa_change as fc
from co.e2e.casespec import fa_change_work as fw
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.fa_change_work_sql import (
    fa_change_work_pick_sql,
    fa_change_work_samples,
    fa_change_work_state_sql,
    fa_work_method_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import bind_tags, conflicts
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "fa-change-work"
_ROUTE = "/v1/fa/changes/create"
_STATE = "9|2026-09-01|0|8"
_DRY = {"ok": True, "dry_run": True, "mode": "validate", "warnings": ["validate_only"]}
_V0 = "1|0|10|1000.0000|1001"
_V1 = "2|1|11|1000.0000|1001"
_V2 = "3|2|12|1000.0000|1001"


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
                row = rows.pop(0)
                return f"ROW:{row}\n" if row else ""
        raise AssertionError("没有准备回答：" + query[:120])


def _run(client: _Replay, sql: _Sql) -> tuple[str, str]:
    operator = SimpleNamespace(acc="803", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=client, operator=operator, year="2026", today="2026-10-03", bag={})
    with mock.patch.object(sp, "run_guarded", sql):
        return fw.FA_CHANGE_WORK_OPS["fa_change_work"](env, CaseSpec("s", "s"), Step("custom"))


def _made(kind: int, version: int) -> dict:
    return {"ok": True, "card": "00001", "asset_no": "A900001", "change_no": f"0000{kind}", "change_type": kind, "period": 9,
            "version": version}


def _answers() -> list:
    return [_DRY, _made(7, 11), _DRY, _made(8, 12)]


def _sql(method: str = "4", pick: str = "00001|A900001", works: tuple[str, str] = ("4|1000.0000|小时|10.0000", "4|1001.0000|小时|10.0000")) -> _Sql:
    return _Sql([
        ("iLastPeriod", [_STATE] * 3),
        ("ISNULL(m.bNeedWorkInfo, 0) = 1", [method]),
        ("COUNT(DISTINCT c2.sCardNum)", [pick]),
        ("COUNT(*) FROM dbo.fa_Vouchers", [_V0, _V0, _V1, _V1, _V1, _V2]),
        ("CONVERT(varchar(6), v.iVoucherType)", ["7|9|11|10", "8|9|12|11"]),
        ("dbo.fa_WorkLoad AS w", list(works)),
    ])


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op(self) -> None:
        cases = fw.fa_change_work_cases()
        self.assertEqual([spec.name for spec in cases], [_NAME])
        spec = cases[0]
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertTrue(spec.requires_login and spec.optional and spec.routes == (_ROUTE,))
        self.assertTrue(ops_run.has_op(spec.steps[-1].sql_name))
        self.assertEqual(spec.tags, frozenset(("arc:fa_card", "fa:change")))

    def test_in_shards_next_to_amount_types(self) -> None:
        shards = Path(__file__).resolve().parents[1] / "shards.json"
        if not shards.is_file():
            self.skipTest("没有私有 shards.json")
        text = shards.read_text(encoding="utf-8")
        self.assertIn('"fa-change-types-amount",\n        "fa-change-work"', text)

    def test_tags_keep_card_writers_apart(self) -> None:
        cases = {spec.name: spec for spec in build_cases({})}
        for other in ("fa-change-cycle", "fa-card-cycle", "report-fa-changes", "fa-change-types-amount"):
            a, b = cases[_NAME], cases[other]
            self.assertTrue(conflicts(bind_tags(a, {}), bind_tags(b, {}), a.exclusive, b.exclusive), other)

    def test_unsupported_no_longer_lists_8(self) -> None:
        self.assertEqual(fc._UNSUPPORTED, (3, 12, 13))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in fa_change_work_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            fa_change_work_state_sql("9'--")

    def test_sql_rules(self) -> None:
        self.assertIn("m.bNeedDepr = 1", fa_work_method_sql())
        pick = fa_change_work_pick_sql()
        for part in ("h.dDisposeDate IS NULL", "h.dInputDate < x.d", "COUNT(DISTINCT c2.sCardNum)", "dbo.fa_DeptScale AS z",
                     "w.bNeedWorkInfo = 0", "st.bNeedDepr = 1"):
            self.assertIn(part, pick)
        state = fa_change_work_state_sql("00001")
        for part in ("c.dblCanWork", "c.sWorkUnit", "MAX(f.sCardID)", "CASE MONTH(x.d) WHEN 1 THEN w.dblWorkT1",
                     "WHEN 12 THEN w.dblWorkT12 ELSE w.dblWorkT0 END", "w.iyear = YEAR(x.d)", "N'dWritableDate'"):
            self.assertIn(part, state)
        self.assertNotIn("w.dblWorkT FROM", state)


class FlowTests(unittest.TestCase):
    def test_pass_sends_work_fields(self) -> None:
        client = _Replay(_answers())
        status, detail = _run(client, _sql())
        self.assertEqual(status, "PASS", detail)
        self.assertIn("U8 保留了 work_done 10", detail)
        sent = [fields for _route, fields in client.calls]
        self.assertEqual([(f["change_type"], f.get("dry_run", False)) for f in sent], [(7, True), (7, False), (8, True), (8, False)])
        seven = sent[1]
        self.assertEqual((seven["value"], seven["work_total"], seven["work_unit"], seven["work_done"]), ("4", 1000, "小时", "10"))
        self.assertEqual(sent[0]["asset_no"], "A900001")
        eight = sent[3]
        self.assertEqual((eight["value"], eight["card"]), ("1001", "00001"))
        self.assertFalse({"work_total", "work_unit", "work_done"} & set(eight))

    def test_done_not_kept_is_noted(self) -> None:
        works = ("4|1000.0000|小时|0.0000", "4|1001.0000|小时|0.0000")
        status, detail = _run(_Replay(_answers()), _sql(works=works))
        self.assertEqual(status, "PASS", detail)
        self.assertIn("不是 work_done 10", detail)

    def test_total_change_must_keep_done(self) -> None:
        works = ("4|1000.0000|小时|10.0000", "4|1001.0000|小时|0.0000")
        status, detail = _run(_Replay(_answers()), _sql(works=works))
        self.assertEqual(status, "FAIL")
        self.assertIn("不应改累计工作量", detail)

    def test_method_must_change(self) -> None:
        works = ("3|0.0000||0.0000", "3|0.0000||0.0000")
        status, detail = _run(_Replay(_answers()), _sql(works=works))
        self.assertEqual(status, "FAIL")
        self.assertIn("改为工作量法后卡片", detail)

    def test_not_applicable(self) -> None:
        client = _Replay([])
        self.assertEqual(_run(client, _sql(method=""))[0], "N/A")
        status, detail = _run(client, _sql(pick=""))
        self.assertEqual(status, "N/A")
        self.assertIn("挑不到", detail)
        self.assertEqual(client.calls, [])


if __name__ == "__main__":
    unittest.main()
