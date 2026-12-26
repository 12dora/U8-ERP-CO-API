"""多通道分片回归的续跑 co/e2e/multi_resume.py：旧报告核对、改动影响、沿用与重跑、合并。不起子进程，不连服务器。"""

from __future__ import annotations

import contextlib
import io
import json
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.e2e import multi
from co.e2e import multi_report as mr
from co.e2e import multi_resume as res

_WAVE0 = ["health", "bad-signature", "account-foreign", "login"]
_CATALOG = tuple(_WAVE0 + ["dispatch-verify", "arrival-verify", "voucher-tax-fix", "report-gl-balance"])
_PLANNED = {
    "main": _WAVE0 + ["arrival-verify", "report-gl-balance"],
    "lane2": _WAVE0 + ["dispatch-verify", "voucher-tax-fix"],
}
_ACCOUNTS = {"main": "801", "lane2": "802"}
_OLD, _HEAD, _HASH = "1" * 40, "2" * 40, "a" * 64
_NOW = datetime(2026, 10, 1, 4, 0, tzinfo=timezone.utc)
_SINCE = "2026-10-01T02:00:00+00:00"


def _tests(names: list[str], bad: dict[str, str]) -> list[dict]:
    return [{"name": n, "case": n, "status": bad.get(n, "PASS"), "detail": "", "duration_ms": 5} for n in names]


def _lane_report(names: list[str], bad: dict[str, str] | None = None, **changes: object) -> dict:
    tests = _tests(names, bad or {})
    good = all(item["status"] in ("PASS", "N/A") for item in tests)
    body = {"overall": "PASS" if good else "FAIL", "rollback_verified": True, "tests": tests, "reasons": [], "git_sha": _OLD}
    body.update(bridge_source_hash=_HASH, **changes)
    return body


def _result(label: str, report: dict, planned: list[str] | None = None) -> mr.LaneResult:
    code = 0 if report["overall"] == "PASS" else 1
    names = tuple(planned or [item["case"] for item in report["tests"]])
    return mr.LaneResult(label, _ACCOUNTS[label], code, report, 1000, "run-" + label, names)


class Base(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.lanes = [
            SimpleNamespace(label=label, report_root=self.root / label, cfg=SimpleNamespace(account=acc, timezone="Asia/Shanghai"))
            for label, acc in _ACCOUNTS.items()
        ]
        self.changed: list[str] = []
        self.dirty = False
        self.ancestor = True
        self.hash = _HASH
        for name, value in {
            "git_sha": lambda: _HEAD,
            "local_hash": lambda: self.hash,
            "is_ancestor": lambda sha: bool(sha) and self.ancestor,
            "kit_dirty": lambda paths: self.dirty,
            "changed_paths": lambda ref: self.changed,
        }.items():
            patch = mock.patch.object(res, name, value)
            patch.start()
            self.addCleanup(patch.stop)
        clock = mock.patch.object(res.daytime, "current_time", lambda: _NOW)
        clock.start()
        self.addCleanup(clock.stop)

    def old(self, reports: dict[str, dict], **changes: object) -> Path:
        for label, report in reports.items():
            self._write(self.root / label / ("run-" + label), report)
        merged = mr.merge([_result(label, report) for label, report in reports.items()], _CATALOG, False, "main")
        merged.update({"evidence_since": _SINCE, **changes})
        return self._write(self.root / "main" / "multi-20261001-100000-00-abcdef", merged)

    @staticmethod
    def _write(folder: Path, report: dict) -> Path:
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "report.json").write_text(json.dumps(report), encoding="utf-8")
        return folder

    def failed_lane2(self, **changes: object) -> dict[str, dict]:
        return {"main": _lane_report(_PLANNED["main"]), "lane2": _lane_report(_PLANNED["lane2"], {"dispatch-verify": "FAIL"}, **changes)}

    def prepare(self, folder: Path, planned: dict | None = None) -> res.Resume:
        return res.prepare(folder, self.lanes, planned or _PLANNED, _CATALOG)

    def finish(self, resume: res.Resume, bad: dict[str, str] | None = None, **changes: object) -> dict:
        new = [_result(label, _lane_report(names, bad, **{"git_sha": _HEAD, **changes})) for label, names in resume.run.items() if names]
        return res.finish(mr.merge([*new, *resume.kept], _CATALOG, False, "main"), resume)

    def refused(self, folder: Path, text: str) -> None:
        with self.assertRaises(res.ResumeError) as caught:
            self.prepare(folder)
        self.assertIn(text, str(caught.exception))


class RefuseTests(Base):
    def test_shape(self) -> None:
        good = self.failed_lane2()
        self.refused(self.old(good, kind="single"), "不是多通道")
        self.refused(self.old(good, dry_run=True), "试运行")
        self.refused(self.old(good, compose={}), "组合模式")
        self.refused(self.root / "missing", "找不到")

    def test_build(self) -> None:
        folder = self.old(self.failed_lane2())
        self.hash = "b" * 64
        self.refused(folder, "桥源码哈希")
        self.hash = ""
        self.refused(self.old(self.failed_lane2(), bridge_source_hash=""), "桥源码哈希")
        self.hash = _HASH
        self.refused(self.old(self.failed_lane2(), git_sha=""), "git_sha")
        self.ancestor = False
        self.refused(folder, "祖先")

    def test_dirty_tree(self) -> None:
        folder = self.old(self.failed_lane2())
        self.dirty = True
        self.refused(folder, "未提交")
        self.assertTrue({"co/bridge/src", "co/e2e", "co/client"} <= set(res.DIRTY_ROOTS))

    def test_day_change_and_age(self) -> None:
        # 2026-09-30 23:30（+08:00）到次日 12:00：不到 13 小时；分别触发超时和隔天。
        self.refused(self.old(self.failed_lane2(), evidence_since="2026-09-30T15:30:00+00:00"), "12 小时")
        early = datetime(2026, 9, 30, 15, 30, tzinfo=timezone.utc)
        self.assertIn("不是当天", res.age_problem(early, early + timedelta(hours=2), ["Asia/Shanghai"]))
        self.assertEqual(res.age_problem(early, early + timedelta(hours=2), ["UTC"]), "")
        self.assertIn("晚于现在", res.age_problem(_NOW + timedelta(minutes=1), _NOW, ["UTC"]))

    def test_since_from_directory_name(self) -> None:
        found = res.since_of({}, "multi-20261001-100000-00-abcdef")
        self.assertEqual(found, datetime(2026, 10, 1, 10, 0).astimezone())
        for report, name in (({}, "renamed"), ({}, "multi-20261399-100000-00-a"), ({"evidence_since": "2026-10-01"}, "x")):
            with self.subTest(name=name), self.assertRaises(res.ResumeError):
                res.since_of(report, name)

    def test_real_ancestor_check_refuses_odd_refs(self) -> None:
        mock.patch.stopall()
        for sha in ("", "HEAD", "--all", "0" * 40):
            self.assertFalse(res.is_ancestor(sha))

    def test_flags_refused_before_anything_starts(self) -> None:
        for flags in (["--dry-run"], ["--compose"], ["--compose-negative"], ["--force-deploy"]):
            out = io.StringIO()
            with self.subTest(flags=flags), mock.patch.object(multi, "prepare") as prepare, contextlib.redirect_stdout(out):
                self.assertEqual(multi.main(["--lane", "main=/nonexistent.json", "--resume", "x", *flags]), 2)
            prepare.assert_not_called()
            self.assertIn("--resume", out.getvalue())


class AffectedTests(unittest.TestCase):
    def test_no_case(self) -> None:
        paths = ["co/e2e/shards.json", "co/e2e/README.md", "co/e2e/tests/test_multi.py", "docs/testing.md", "CHANGELOG.md", "co/client/tests/test_a.py"]
        self.assertEqual(res.affected(paths, _CATALOG), (set(), []))

    def test_harness_affects_all(self) -> None:
        for path in (
            "co/e2e/flow.py", "co/e2e/casespec/catalog.py", "co/e2e/casespec/coverage.py", "co/e2e/remote/deploy.ps1",
            "co/e2e/reconcile.py", "co/client/u8co_client.py", "co/client/u8co_cli.py", "co/probe/comprobe.py", "co/SafePath.ps1",
        ):
            with self.subTest(path=path):
                self.assertEqual(res.affected([path, "docs/a.md"], _CATALOG), (set(_CATALOG), [path]))

    def test_mapped_file_affects_its_cases_without_wave0(self) -> None:
        self.assertEqual(res.affected(["co/client/u8co_tax_fix.py"], _CATALOG), ({"voucher-tax-fix"}, []))


class KeepTests(Base):
    def test_only_failed_case_and_wave0_rerun(self) -> None:
        resume = self.prepare(self.old(self.failed_lane2()))
        self.assertEqual(resume.run, {"main": [], "lane2": _WAVE0 + ["dispatch-verify"]})
        report = self.finish(resume)
        self.assertEqual((report["overall"], report["reasons"], report["missing"]), ("PASS", [], []))
        self.assertEqual((report["git_sha"], report["bridge_source_hash"]), (_HEAD, _HASH))
        self.assertEqual(report["resumed_from"], "multi-20261001-100000-00-abcdef")
        self.assertEqual(report["evidence_since"], _SINCE)
        pairs = [(item["lane"], item["case"]) for item in report["tests"]]
        self.assertEqual(sorted(pairs), sorted((label, name) for label, names in _PLANNED.items() for name in names))
        rows = [(row["lane"], row.get("reused_from", ""), row["counts"]["PASS"], row["rollback_verified"]) for row in report["lanes"]]
        old = report["resumed_from"]
        self.assertEqual(rows, [("lane2", "", 5, True), ("main", old, 6, True), ("lane2", old, 1, True)])
        self.assertEqual({item["case"] for item in report["tests"] if item.get("reused") and item["lane"] == "lane2"}, {"voucher-tax-fix"})
        self.assertIn(f"沿用 {old} 的 7 条结果", mr.render_markdown(report))

    def test_affected_case_rerun(self) -> None:
        self.changed = ["co/client/u8co_tax_fix.py"]
        self.assertEqual(self.prepare(self.old(self.failed_lane2())).run["lane2"], _PLANNED["lane2"])
        self.changed = ["co/e2e/flow.py"]
        resume = self.prepare(self.old(self.failed_lane2()))
        self.assertEqual((resume.run, resume.kept), (_PLANNED, []))
        self.assertNotIn("evidence_since", self.finish(resume))

    def test_moved_case_runs_on_new_lane(self) -> None:
        planned = {"main": _PLANNED["main"] + ["voucher-tax-fix"], "lane2": _WAVE0 + ["dispatch-verify"]}
        resume = self.prepare(self.old(self.failed_lane2()), planned)
        self.assertEqual(resume.run["main"], _WAVE0 + ["voucher-tax-fix"])
        self.assertEqual([(item.label, len(item.planned)) for item in resume.kept], [("main", 2)])

    def test_whole_lane_reruns(self) -> None:
        cases = {
            "rollback": ({"rollback_verified": False}, "rollback_verified"),
            "other reason": ({"reasons": ["未能重新启动服务"]}, "用例以外"),
        }
        for name, (changes, note) in cases.items():
            with self.subTest(name=name):
                resume = self.prepare(self.old(self.failed_lane2(**changes)))
                self.assertEqual(resume.run, {"main": [], "lane2": _PLANNED["lane2"]})
                self.assertIn(note, resume.notes[-1])
                self.assertEqual(self.finish(resume)["overall"], "PASS")

    def test_lane_problem(self) -> None:
        row = {"lane": "a", "account": "801", "rollback_verified": True, "exit_code": 1, "overall": "FAIL", "report": "r"}
        self.assertEqual(res.lane_problem([row], "801", lambda name: {"reasons": []}), "")
        self.assertIn("读不到", res.lane_problem([row], "801", lambda name: None))
        self.assertIn("没有这条通道", res.lane_problem([], "801", lambda name: None))
        self.assertIn("账套", res.lane_problem([row], "802", lambda name: None))
        self.assertIn("没有正常跑完", res.lane_problem([dict(row, exit_code=-9)], "801", lambda name: None))
        self.assertIn("rollback", res.lane_problem([dict(row, reused_from="x"), dict(row, rollback_verified=False)], "801", lambda name: None))

    def test_duplicate_skip_and_na_rows(self) -> None:
        rows = [("a", "PASS"), ("a", "PASS"), ("b", "SKIP"), ("c", "N/A"), ("d", "FAIL")]
        report = {"tests": [{"lane": "main", "case": case, "status": status} for case, status in rows]}
        self.assertEqual(set(res.good_tests(report, "main")), {"c"})


class SplitTests(unittest.TestCase):
    def test_tail_runs_with_any_rerun(self) -> None:
        names = ["health", "a", "b", "close"]
        always = {"health", "close"}
        self.assertEqual(res.split_lane(names, {"health", "b", "close"}, always), (["health", "a", "close"], ["b"]))
        self.assertEqual(res.split_lane(names, set(names), always), ([], names))


class FinishTests(Base):
    def test_new_failures_fail(self) -> None:
        resume = self.prepare(self.old(self.failed_lane2()))
        for bad, changes in (({"dispatch-verify": "FAIL"}, {}), ({"dispatch-verify": "SKIP"}, {}), ({}, {"rollback_verified": False})):
            with self.subTest(bad=bad, changes=changes):
                self.assertEqual(self.finish(resume, bad, **changes)["overall"], "FAIL")

    def test_missing_pair_fails_even_when_catalog_complete(self) -> None:
        planned = dict(_PLANNED, lane2=_PLANNED["lane2"] + ["arrival-verify"])
        resume = self.prepare(self.old(self.failed_lane2()), planned)
        self.assertIn("arrival-verify", resume.run["lane2"])
        new = _result("lane2", _lane_report(_WAVE0 + ["dispatch-verify"], git_sha=_HEAD), resume.run["lane2"])
        report = res.finish(mr.merge([new, *resume.kept], _CATALOG, False), resume)
        self.assertEqual((report["missing"], report["overall"]), ([], "FAIL"))
        self.assertIn("缺通道用例结果：lane2/arrival-verify", report["reasons"])

    def test_build_moved_during_run(self) -> None:
        report = self.finish(self.prepare(self.old(self.failed_lane2())), git_sha="3" * 40)
        self.assertEqual((report["overall"], report["git_sha"], report["bridge_source_hash"]), ("FAIL", "", ""))

    def test_failed_then_na_fails(self) -> None:
        report = self.finish(self.prepare(self.old(self.failed_lane2())), {"dispatch-verify": "N/A"})
        self.assertEqual(report["overall"], "FAIL")
        self.assertTrue(any("lane2/dispatch-verify" in text and "重跑后为 N/A" in text for text in report["reasons"]))

    def test_resumed_twice(self) -> None:
        first = self.prepare(self.old(self.failed_lane2()))
        again = self.finish(first, {"dispatch-verify": "FAIL"})
        self._write(self.root / "lane2" / "run-lane2", _lane_report(first.run["lane2"], {"dispatch-verify": "FAIL"}))
        folder = self._write(self.root / "main" / "multi-20261001-110000-00-fedcba", again)
        second = self.prepare(folder)
        self.assertEqual(second.run, {"main": [], "lane2": _WAVE0 + ["dispatch-verify"]})
        report = self.finish(second)
        self.assertEqual((report["overall"], report["evidence_since"]), ("PASS", _SINCE))
        self.assertEqual(report["resumed_from"], folder.name)
        self.assertEqual(len(report["tests"]), sum(len(names) for names in _PLANNED.values()))


class MultiWiringTests(Base):
    def test_idle_lane_not_started(self) -> None:
        folder = self.old(self.failed_lane2())
        args = multi._parser().parse_args(["--lane", "main=a", "--lane", "lane2=b", "--resume", str(folder)])
        with (
            mock.patch.object(multi, "load_lanes", return_value=self.lanes),
            mock.patch.object(multi, "known_names", return_value=_CATALOG),
            mock.patch.object(multi, "plan_cases", return_value=(dict(_PLANNED), "main", {}, {})),
            mock.patch.object(multi, "daytime_refusal", return_value="") as daytime,
        ):
            run = multi.prepare(args, multi.Options(), "20261001-120000")
        self.assertEqual([(child.lane.label, child.cases) for child in run.children], [("lane2", _WAVE0 + ["dispatch-verify"])])
        self.assertEqual([lane.label for lane in daytime.call_args.args[0]], ["lane2"])
        collected = _result("lane2", _lane_report(run.children[0].cases, git_sha=_HEAD))
        with mock.patch.object(multi, "collect", return_value=collected):
            self.assertEqual(multi.merged_report(run)["overall"], "PASS")


if __name__ == "__main__":
    unittest.main()
