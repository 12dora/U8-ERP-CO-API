"""归属线的限制与均衡、实测结果叠加、全线 N/A 提醒。不连接服务器，只读写临时目录。"""

from __future__ import annotations

import io
import json
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest import mock

from co.e2e import shard_assign, shard_balance, shard_evidence
from co.e2e import shard_recompute as sr
from co.e2e.casespec import catalog
from co.e2e.multi_report import unproven_warnings

HEAD = ["health", "bad-signature", "account-foreign", "login"]
CATALOG = [*HEAD, "a", "b", "c", "d"]
ALL_PASS = {name: "PASS" for name in CATALOG[1:]}


def _run(statuses: dict[str, str], cost: dict[str, int] | None = None, in_session: bool = False) -> shard_evidence.Run:
    return shard_evidence.Run(statuses, cost or {}, 0, in_session)


def _owners(table: dict) -> dict[str, str]:
    return {name: label for label, names in table["lanes"].items() for name in names}


def _doc(**extra: object) -> dict:
    doc = {"version": 2, "wave0": HEAD, "lanes": {"main": [], "one": []}, "default_lane": "main"}
    return doc | extra


class BalanceTest(unittest.TestCase):
    def test_restricted_cases_stay_inside_and_free_ones_fill_the_rest(self) -> None:
        options = {"a": {"one": 50}, "b": {"one": 30, "two": 30}, "c": {"one": 20, "two": 20}}
        got = shard_balance.balance(options, {"one": 0, "two": 0}, {}, "one")
        self.assertEqual(got, {"a": "one", "b": "two", "c": "two"})

    def test_current_owner_is_kept_when_already_even(self) -> None:
        options = {"a": {"one": 10, "two": 10}, "b": {"one": 10, "two": 10}}
        got = shard_balance.balance(options, {"one": 0, "two": 0}, {"a": "two", "b": "one"}, "one")
        self.assertEqual(got, {"a": "two", "b": "one"})

    def test_moves_off_the_longest_lane_until_no_gain(self) -> None:
        options = {name: {"one": 10, "two": 10} for name in "abcd"}
        loads = {"one": 0, "two": 0}
        got = shard_balance.balance(options, loads, dict.fromkeys("abcd", "one"), "one")
        self.assertEqual(sorted(got.values()), ["one", "one", "two", "two"])
        self.assertEqual(loads, {"one": 0, "two": 0})

    def test_move_uses_the_cost_on_the_target_lane(self) -> None:
        # 挪过去反而更长的不挪。
        options = {"a": {"one": 10, "two": 100}}
        self.assertEqual(shard_balance.balance(options, {"one": 50, "two": 0}, {"a": "one"}, "one"), {"a": "one"})

    def test_candidates_apply_limits_known_na_and_reserve(self) -> None:
        passed = ["one", "two", "three"]
        self.assertEqual(shard_balance.candidates(passed, None, [], ["three"]), ["one", "two"])
        self.assertEqual(shard_balance.candidates(passed, ("two", "three"), [], ["three"]), ["two"])
        self.assertEqual(shard_balance.candidates(passed, ("three",), [], ["three"]), ["three"])
        self.assertEqual(shard_balance.candidates(passed, None, ["one", "two"], []), ["three"])

    def test_parked_keeps_a_fitting_owner(self) -> None:
        self.assertEqual(shard_balance.parked("one", ["one"], ()), "one")
        self.assertEqual(shard_balance.parked("main", ["one"], ()), "one")
        self.assertEqual(shard_balance.parked("main", [], ("two", "one")), "two")
        self.assertIsNone(shard_balance.parked("main", [], ()))

    def test_parked_never_leaves_the_limit(self) -> None:
        self.assertEqual(shard_balance.parked(None, ["one"], ("two",)), "two")
        self.assertEqual(shard_balance.parked("one", ["one"], ("two",)), "two")
        self.assertEqual(shard_balance.parked("main", ["one", "two"], ("three", "two")), "two")


class FormatTest(unittest.TestCase):
    def test_limits_and_reserve_are_parsed_and_written_back(self) -> None:
        doc = _doc(limits=[{"lanes": ["one"], "cases": ["b", "a"]}], reserve=["one"])
        assign = shard_assign.from_dict(doc)
        self.assertEqual(assign.limits, {"a": ("one",), "b": ("one",)})
        self.assertEqual(assign.reserve, ("one",))
        self.assertEqual(shard_balance.limits_list(assign.limits, CATALOG), [{"lanes": ["one"], "cases": ["a", "b"]}])

    def test_bad_values_are_refused(self) -> None:
        for extra in (
            {"limits": {"a": ["one"]}},
            {"limits": [{"lanes": [], "cases": ["a"]}]},
            {"limits": [{"lanes": ["one"], "cases": ["a"]}, {"lanes": ["main"], "cases": ["a"]}]},
            {"limits": [{"lanes": ["nine"], "cases": ["a"]}]},
            {"reserve": ["nine"]},
            {"reserve": "one"},
        ):
            with self.assertRaises(ValueError, msg=str(extra)):
                shard_assign.from_dict(_doc(**extra))

    def test_pin_must_fit_its_limit(self) -> None:
        doc = _doc(lanes={"main": [], "one": ["a"]}, pinned={"one": ["a"]}, limits=[{"lanes": ["main"], "cases": ["a"]}])
        with self.assertRaisesRegex(ValueError, "limits"):
            shard_assign.from_dict(doc)

    def test_version_1_cannot_carry_them(self) -> None:
        with self.assertRaisesRegex(ValueError, "version"):
            shard_assign.from_dict(dict(_doc(reserve=["one"]), version=1))


class RecomputePolicyTest(unittest.TestCase):
    def test_limit_keeps_a_case_off_other_passing_lanes_and_is_kept(self) -> None:
        cost = {"a": 100, "b": 100}
        runs = {"main": _run(ALL_PASS, cost), "one": _run(ALL_PASS, cost)}
        old = shard_assign.from_dict(_doc(limits=[{"lanes": ["one"], "cases": ["a", "b"]}]))
        got = sr.recompute(runs, CATALOG, old)
        self.assertEqual((_owners(got)["a"], _owners(got)["b"]), ("one", "one"))
        self.assertEqual(got["limits"], [{"lanes": ["one"], "cases": ["a", "b"]}])

    def test_known_na_lane_is_not_chosen_and_keeps_a_case_nobody_passes(self) -> None:
        runs = {"main": _run(dict(ALL_PASS, b="N/A")), "one": _run(dict(ALL_PASS, b="N/A"))}
        old = shard_assign.from_dict(_doc(known_na={"main": {"a": "原因"}, "one": {"b": "原因"}}))
        got = sr.recompute(runs, CATALOG, old)
        self.assertEqual((_owners(got)["a"], _owners(got)["b"]), ("one", "one"))

    def test_limit_wins_over_a_known_na_lane_nobody_passes(self) -> None:
        runs = {"main": _run(dict(ALL_PASS, a="N/A")), "one": _run(dict(ALL_PASS, a="N/A"))}
        old = shard_assign.from_dict(_doc(known_na={"main": {"a": "原因"}}, limits=[{"lanes": ["one"], "cases": ["a"]}]))
        self.assertEqual(_owners(sr.recompute(runs, CATALOG, old))["a"], "one")

    def test_reserve_lane_only_takes_what_nobody_else_can(self) -> None:
        runs = {"main": _run(dict(ALL_PASS, d="N/A")), "one": _run(ALL_PASS, dict.fromkeys("abcd", 10))}
        got = sr.recompute(runs, CATALOG, shard_assign.from_dict(_doc(reserve=["one"])))
        self.assertEqual(got["lanes"]["one"], ["d"])
        self.assertEqual(got["reserve"], ["one"])

    def test_limited_to_an_absent_class_lane_is_still_listed_there(self) -> None:
        classes = {"extra": {"lanes": ["two"], "everywhere": []}}
        old = shard_assign.from_dict(_doc(lane_classes=classes, limits=[{"lanes": ["two"], "cases": ["a"]}]))
        got = sr.recompute({"main": _run(ALL_PASS), "one": _run(ALL_PASS)}, CATALOG, old)
        self.assertEqual(got["lanes"]["two"], ["a"])
        planned = shard_assign.plan(shard_assign.from_dict(got), CATALOG, {"main": "甲", "one": "乙"})
        self.assertIn("a", planned["甲"])


class EvidenceTest(unittest.TestCase):
    def test_latest_result_wins(self) -> None:
        got = shard_evidence.overlay([_run({"a": "FAIL"}, {"a": 1}), _run({"a": "PASS"}, {"a": 2})])
        self.assertEqual((got.statuses["a"], got.durations["a"]), ("PASS", 2))

    def test_session_pass_does_not_override_a_full_run_na(self) -> None:
        older = _run({"a": "N/A", "b": "FAIL"})
        session = _run({"a": "PASS", "b": "PASS", "c": "PASS"}, in_session=True)
        got = shard_evidence.overlay([older, session])
        self.assertEqual(got.statuses, {"a": "N/A", "b": "PASS", "c": "PASS"})
        self.assertEqual(shard_evidence.overlay([older, session, _run({"a": "PASS"})]).statuses["a"], "PASS")

    def test_history_reads_runs_in_name_order_and_skips_merged_and_dry(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            for folder, extra in (("2-b", {}), ("1-a", {}), ("multi-9", {}), ("3-c", {"dry_run": True}), ("4-d", {"tests": []})):
                path = Path(tmp) / folder / "report.json"
                path.parent.mkdir()
                path.write_text(json.dumps({"tests": [{"case": folder, "status": "PASS"}]} | extra), encoding="utf-8")
            got = shard_evidence.history(tmp)
        self.assertEqual([list(run.statuses) for run in got], [["1-a"], ["2-b"]])
        with self.assertRaises(ValueError):
            shard_evidence.history("/nonexistent/reports")

    def test_cli_history_counts_as_evidence(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            old = root / "one" / "1" / "report.json"
            old.parent.mkdir(parents=True)
            old.write_text(json.dumps({"tests": [{"case": "b", "status": "PASS"}]}), encoding="utf-8")
            for label, status in (("main", "N/A"), ("one", "PASS")):
                (root / (label + ".json")).write_text(json.dumps({"tests": [{"case": "a", "status": status}]}), encoding="utf-8")
            argv = ["recompute", "--assign", str(root / "shards.json"), "--write"]
            argv += [f"--report={label}={root / (label + '.json')}" for label in ("main", "one")]
            with mock.patch.object(catalog, "known_names", return_value=tuple(CATALOG)):
                with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()) as err:
                    self.assertEqual(shard_assign.main([*argv, f"--history=one={root / 'one'}"]), 0)
                    self.assertEqual(shard_assign.main([*argv, f"--history=nine={root / 'one'}"]), 2)
            got = shard_assign.load(root / "shards.json")
        self.assertEqual(got.lanes["one"], ("a", "b"))
        self.assertIn("nine", err.getvalue())


class InvalidTableTest(unittest.TestCase):
    def test_write_refuses_to_replace_an_invalid_table(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            table = root / "shards.json"
            table.write_text(json.dumps(_doc(reserve=["nine"])), encoding="utf-8")
            report = root / "main.json"
            report.write_text(json.dumps({"tests": [{"case": "a", "status": "PASS"}]}), encoding="utf-8")
            argv = ["recompute", "--assign", str(table), f"--report=main={report}", "--allow-partial"]
            before = table.read_text(encoding="utf-8")
            with mock.patch.object(catalog, "known_names", return_value=tuple(CATALOG)):
                with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()) as err:
                    self.assertEqual(shard_assign.main([*argv, "--write"]), 2)
                    self.assertEqual(shard_assign.main(argv), 0)
            self.assertEqual(table.read_text(encoding="utf-8"), before)
        self.assertIn("不覆盖", err.getvalue())


class UnprovenWarningTest(unittest.TestCase):
    def test_na_on_every_lane_without_a_note_is_reported(self) -> None:
        rows = [("a", "one", "N/A"), ("a", "two", "N/A"), ("b", "one", "N/A"), ("b", "two", "PASS"), ("c", "one", "N/A")]
        tests = [{"case": case, "lane": lane, "status": status} for case, lane, status in rows]
        got = unproven_warnings(tests, {"one": {"c": "原因"}})
        self.assertEqual(len(got), 1)
        self.assertTrue(got[0].endswith("：a"), got[0])

    def test_note_on_one_of_two_lanes_is_still_reported(self) -> None:
        tests = [{"case": "a", "lane": lane, "status": "N/A"} for lane in ("one", "two")]
        self.assertTrue(unproven_warnings(tests, {"two": {"a": "原因"}}))
        self.assertEqual(unproven_warnings(tests, {"one": {"a": "原因"}, "two": {"a": "原因"}}), [])

    def test_note_on_another_lane_does_not_count(self) -> None:
        tests = [{"case": "a", "lane": "two", "status": "N/A"}]
        self.assertTrue(unproven_warnings(tests, {"one": {"a": "原因"}}))
        self.assertEqual(unproven_warnings(tests, {"two": {"a": "原因"}}), [])


if __name__ == "__main__":
    unittest.main()
