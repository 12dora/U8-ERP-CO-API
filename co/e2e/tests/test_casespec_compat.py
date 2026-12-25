"""兼容性自检用例（compat）的登记、形状判定和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from pathlib import Path
from types import SimpleNamespace

from co.client.u8co_client import U8CoError
from co.e2e.casespec import ops_run, runner
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.compat import compat_cases, compat_check, shape_problem, total_changes
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.tags import auto_tags, conflicts
from co.e2e import shard_assign
from co.e2e.shard_assign import wave0_of
from co.e2e.tests import support

_NAME = "compat"
_ROUTE = "/v1/compat/check"
_SPEC = CaseSpec(_NAME, "s")
_STEP = Step("custom", sql_name="compat_check")
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answer: object) -> None:
        self.answer = answer
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        if isinstance(self.answer, U8CoError):
            raise self.answer
        return self.answer


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="999", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-09-28", bag={})


def _section(name: str, status: str = "ok", changes: int = 0) -> dict:
    return {"name": name, "status": status, "items": 3, "changes": changes, "error": None}


def _reply(summary: str = "ok", **statuses: str) -> dict:
    names = ("signatures", "components", "assemblies", "eai", "patches")
    sections = [_section(name, statuses.get(name, "ok")) for name in names]
    return {"ok": True, "summary": summary, "checked_at": "2026-09-28T00:00:00Z", "baseline": None,
            "sections": sections, "databases": [], "changes": [], "changes_truncated": False}


def _run(answer: object) -> tuple[str, str, _Replay]:
    client = _Replay(answer)
    status, detail = compat_check(_env(client), _SPEC, _STEP)
    return status, detail, client


def _error(status: int, code: str = "x") -> U8CoError:
    return U8CoError(status, code, "m")


class CatalogTests(unittest.TestCase):
    def test_registered_after_login_outside_wave0(self) -> None:
        names = list(known_names())
        self.assertEqual(names.count(_NAME), 1)
        self.assertEqual(names[names.index("login") + 1], _NAME)
        self.assertNotIn(_NAME, wave0_of(names))
        spec = compat_cases()[0]
        self.assertTrue(spec.requires_login)
        self.assertFalse(spec.optional)
        self.assertEqual((spec.needs, spec.data, spec.routes), ((), (), (_ROUTE,)))
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_conflicts_with_nothing(self) -> None:
        mine = auto_tags(compat_cases()[0])
        for other in ("sale-verify", "gl-cycle", "report-account-readiness"):
            spec = next(item for item in known_cases() if item.name == other)
            self.assertFalse(conflicts(mine, auto_tags(spec)), other)

    def test_changed_files_pick_the_case(self) -> None:
        names = list(known_names())
        for path in (
            "co/bridge/src/CompatEngine.cs",
            "co/bridge/src/CompatSelfTest.cs",
            "co/bridge/src/SigCheck.cs",
            "co/client/u8co_compat.py",
            "api/u8co_api/co_models_compat.py",
            "api/u8co_api/co_routes_compat.py",
        ):
            self.assertIn(_NAME, select_changed([path], names), path)
        self.assertNotIn(_NAME, select_changed(["api/u8co_api/bridge_watch.py"], names))

    def test_runs_on_every_lane(self) -> None:
        # 私有分片表；公开树里没有（分片表由使用者自己生成，缺省分到默认通道）。
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        assign = shard_assign.load(_SHARDS)
        self.assertIn(_NAME, assign.everywhere)
        names = list(known_names())
        every = {label: label for label in assign.labels()}
        required = {label: label for label in assign.labels() - assign.optional()}
        for lanes in (every, required):
            plan = shard_assign.plan(assign, names, lanes, [])
            self.assertEqual(set(plan), set(lanes))
            for label, cases in plan.items():
                with self.subTest(lane=label, lanes=len(lanes)):
                    self.assertEqual(cases.count(_NAME), 1)
                    self.assertGreater(cases.index(_NAME), cases.index("login"))
        # 归属线最多一条（没列在 lanes 里就落到 default_lane）
        self.assertLessEqual(sum(_NAME in names_ for names_ in assign.lanes.values()), 1)


def known_cases() -> list[CaseSpec]:
    from co.e2e.casespec.catalog import build_cases

    return build_cases({})


def _run_case(answer: object) -> list[tuple[str, str, str]]:
    """经正常的用例入口 run_one 跑一遍，返回写进报告的行（名字、状态、说明）。"""
    rows: list[tuple[str, str, str]] = []
    ctx = SimpleNamespace(add_test=lambda name, status, detail, extra=None: rows.append((name, status, detail)), stop=None)
    env = _env(_Replay(answer))
    env.ctx, env.bag = ctx, {"login": "1"}
    runner.run_one(env, compat_cases()[0])
    return rows


class RunnerTests(unittest.TestCase):
    def test_case_is_observing(self) -> None:
        self.assertTrue(compat_cases()[0].observe)

    def test_report_row_keeps_the_pass_detail(self) -> None:
        reply = _reply("drift", components="drift")
        reply["sections"][1]["changes"] = 2
        (name, status, detail), = _run_case(reply)
        self.assertEqual(status, "PASS")
        title = compat_cases()[0].title
        self.assertEqual(name, title)
        self.assertTrue(detail.startswith(title + "；"), detail)
        self.assertIn("summary drift", detail)
        self.assertIn("components drift", detail)
        self.assertIn("差异 2 条", detail)

    def test_report_row_of_failure_and_not_applicable_keep_their_reason(self) -> None:
        (_n, status, detail), = _run_case(_reply("drift", signatures="drift"))
        self.assertEqual(status, "FAIL")
        self.assertIn("COM 签名自检不通过", detail)
        (_n, status, detail), = _run_case(_error(404, "not_found"))
        self.assertEqual(status, "N/A")
        self.assertIn("旧版桥", detail)

    def test_skipped_without_login(self) -> None:
        rows: list[tuple[str, str, str]] = []
        ctx = SimpleNamespace(add_test=lambda name, status, detail, extra=None: rows.append((name, status, detail)), stop=None)
        env = _env(_Replay(_reply()))
        env.ctx = ctx
        runner.run_one(env, compat_cases()[0])
        self.assertEqual([row[1] for row in rows], ["SKIP"])


class ReplayTests(unittest.TestCase):
    def test_pass_records_summary_sections_and_total_changes(self) -> None:
        reply = _reply("drift", components="drift", patches="new")
        reply["sections"][1]["changes"] = 2
        reply["databases"] = [{"key": "UFDATA_801_2024", "status": "drift", "changes": 3}]
        status, detail, client = _run(reply)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("summary drift", detail)
        self.assertIn("signatures ok", detail)
        self.assertIn("components drift", detail)
        self.assertIn("patches new", detail)
        self.assertIn("差异 5 条", detail)
        route, sent = client.calls[0]
        self.assertEqual(route, _ROUTE)
        self.assertEqual((sent["acc"], sent["operator"]), ("999", "OP-001"))
        self.assertEqual(set(sent), {"acc", "year", "operator", "password", "date"})

    def test_detail_counts_recorded_and_drifting_items(self) -> None:
        reply = _reply("drift", eai="drift")
        reply["sections"][3]["changes"] = 2
        reply["recorded"] = 41
        status, detail, _client = _run(reply)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("自动记录 41 条，差异 2 条", detail)
        self.assertNotIn("自动记录", _run(_reply())[1])

    def test_signature_failure_names_the_rows(self) -> None:
        reply = _reply("drift", signatures="drift")
        reply["changes"] = [
            {"scope": "eai", "key": "Dir.xml", "change": "changed"},
            {"scope": "signatures", "key": "st|Demo.Component|Save", "change": "added", "after": "missing"},
        ]
        status, detail, _client = _run(reply)
        self.assertEqual(status, "FAIL")
        self.assertIn("st|Demo.Component|Save missing", detail)
        self.assertNotIn("Dir.xml", detail)

    def test_no_baseline_and_pending_pass(self) -> None:
        self.assertEqual(_run(_reply("no_baseline", signatures="new", components="new"))[0], "PASS")
        self.assertEqual(_run(_reply("pending", signatures="unknown"))[0], "PASS")

    def test_signature_drift_fails(self) -> None:
        status, detail, _client = _run(_reply("drift", signatures="drift"))
        self.assertEqual(status, "FAIL")
        self.assertIn("signatures drift", detail)

    def test_404_is_not_applicable_on_an_old_bridge(self) -> None:
        status, detail, _client = _run(_error(404, "not_found"))
        self.assertEqual(status, "N/A")
        self.assertIn("旧版桥", detail)

    def test_other_http_errors_fail(self) -> None:
        for status_code, code in ((403, "no_permission"), (503, "busy_timeout"), (422, "login_failed"), (500, "internal")):
            status, detail, _client = _run(_error(status_code, code))
            self.assertEqual(status, "FAIL", code)
            self.assertIn(str(status_code), detail)
            self.assertIn(code, detail)

    def test_shape_problems_fail(self) -> None:
        good = _reply()
        self.assertEqual(shape_problem(good), "")
        broken = (
            {**good, "ok": False},
            {**good, "summary": "fine"},
            {**good, "sections": "x"},
            {**good, "sections": [{"name": "signatures"}]},
            {**good, "sections": [s for s in good["sections"] if s["name"] != "signatures"]},
            {**good, "databases": {}},
            {**good, "recorded": -1},
            {**good, "recorded": "3"},
        )
        for payload in broken:
            with self.subTest(payload=payload):
                self.assertNotEqual(shape_problem(payload), "")
                self.assertEqual(_run(payload)[0], "FAIL")

    def test_total_changes_ignores_junk(self) -> None:
        payload = {"sections": [{"changes": 2}, {"changes": -1}, {"changes": True}, {}], "databases": [{"changes": 4}]}
        self.assertEqual(total_changes(payload), 6)


if __name__ == "__main__":
    unittest.main()
