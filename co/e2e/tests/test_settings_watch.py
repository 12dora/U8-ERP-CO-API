"""每日设置监视：编排、配置、SQL 生成。全部用假的外部动作，不连正式桥、不连通道。"""

from __future__ import annotations

import contextlib
import io
import json
import stat
import tempfile
import unittest
from datetime import datetime, timezone
from pathlib import Path
from unittest import mock

from co.e2e import settings_watch as watch
from co.e2e import settings_watch_conf as wconf
from co.e2e import settings_watch_sync as sync
from co.e2e.casespec.catalog import known_names
from co.e2e.settings_parse import ConfigError
from co.e2e.settings_watch_ops import LiveOps, Result, check_parts
from co.e2e.tests import support

_FIXTURE = Path(__file__).resolve().parents[3] / "co" / "client" / "tests" / "fixtures" / "settings_fingerprint_detail.json"
PROD = "001"
CASES = known_names()[:2]
# 2026-12-15 02:30 上海：星期二，业务时间之外；2026-12-14 10:00 上海：星期一，业务时间内。
NIGHT = datetime(2026, 12, 14, 18, 30, tzinfo=timezone.utc)
DAY = datetime(2026, 12, 14, 2, 0, tzinfo=timezone.utc)


def part(name: str, label: str, digest: str) -> dict:
    return {"part": name, "label": label, "hash": digest, "items": 3}


def fixture() -> dict:
    """桥明细响应形状的唯一定义（桥源码、API 模型、这里的解析都对着它测）。"""
    return json.loads(_FIXTURE.read_text(encoding="utf-8"))


def data_page(table: str = "AA_Agreement") -> dict:
    return {
        "ok": True,
        "acc": PROD,
        "part": "x",
        "table": table,
        "db": "data",
        "copyable": True,
        "replace": "table",
        "columns": ["cCode", "cName"],
        "key": ["cCode"],
        "identity": "",
        "scope": [],
        "rows": [["B1", "名称一"], ["B2", None]],
        "offset": 0,
        "limit": 500,
        "total": 2,
        "has_more": False,
    }


def schema_page() -> dict:
    return {**fixture()["schema_page"], "acc": PROD}


class FakeOps:
    def __init__(self, parts: list[dict], details: dict | None = None, cfg=None) -> None:
        self.parts = parts
        self.details = details or {}
        # 没登记明细的这些部分按结构（不可复制）返回；其余没登记的读取就是出错。
        self.passive = {"p-view"}
        self.detail_calls: list[str] = []
        self.cfg = cfg or support.lane_config("802")
        self.codes: dict[str, int] = {}
        self.failed = ["case_a"]
        self.calls: list[str] = []
        self.sql: list[str] = []
        self.e2e_args: list[list[str]] = []
        self.fingerprint_error = False
        self.raise_in_e2e = False

    def fingerprint(self, account) -> list[dict]:
        if self.fingerprint_error:
            raise RuntimeError("正式桥返回 500 internal")
        return self.parts

    def detail(self, account, part_id: str) -> list[dict]:
        self.detail_calls.append(part_id)
        if part_id not in self.details and part_id in self.passive:
            return [schema_page()]
        return self.details[part_id]

    def lane_cfg(self, lane: str):
        return self.cfg

    def session(self, lane: str, args: list[str]) -> Result:
        self.calls.append(args[0])
        if args[0] == "sql":
            self.sql.append(Path(args[args.index("--file") + 1]).read_text(encoding="utf-8"))
            self.sql_db = args[args.index("--db") + 1]
        return Result(self.codes.get(args[0], 0), "输出 " + args[0])

    def e2e(self, lane: str, args: list[str]) -> Result:
        self.calls.append("e2e")
        self.e2e_args.append(args)
        if self.raise_in_e2e:
            raise RuntimeError("子进程出错")
        return Result(self.codes.get("e2e", 0), "run output")

    def failed_cases(self, out: str) -> list[str]:
        return self.failed


def conf(**extra) -> wconf.WatchConf:
    data = {
        "accounts": {PROD: {"bridge_url": "http://192.0.2.20:18089/u8co", "secret_file": "/s", "lanes": ["/lanes/802.json"]}},
        "state_file": "/nonexistent/state.json",
        "cases": list(CASES),
    }
    data.update(extra)
    return wconf.parse(data, known_names())


def state_with(parts: list[dict]) -> dict:
    return {"accounts": {PROD: {"parts": {p["part"]: p["hash"] for p in parts}, "checked_at": "t", "result": "pass"}}}


def run(ops: FakeOps, state: dict, wc: wconf.WatchConf | None = None, flags: watch.Flags | None = None, now=NIGHT):
    saved: list[dict] = []
    ctx = watch.Ctx(ops, wc or conf(), flags or watch.Flags())
    report = watch.run(ctx, state, lambda s: saved.append(json.loads(json.dumps(s))), now)
    return report, saved


OLD = [part("p-bank", "银行档案", "h1"), part("p-view", "销售参照视图", "v1")]
NEW_DATA = [part("p-bank", "银行档案", "h2"), part("p-view", "销售参照视图", "v1")]


class FlowTests(unittest.TestCase):
    def test_first_run_records_baseline_only(self) -> None:
        ops = FakeOps(OLD)
        report, saved = run(ops, {"accounts": {}})
        self.assertEqual((report.code, report.status, report.message), (0, "up", "已记录设置基线"))
        self.assertEqual(ops.calls, [])
        self.assertEqual(saved[0]["accounts"][PROD]["result"], "baseline")

    def test_unchanged_pushes_up_and_touches_nothing(self) -> None:
        ops = FakeOps(OLD)
        report, saved = run(ops, state_with(OLD))
        self.assertEqual((report.code, report.status, report.message), (0, "up", "设置无变化"))
        self.assertEqual(ops.calls, [])
        self.assertEqual(saved, [])

    def test_changed_data_part_synced_then_verified(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        state = state_with(OLD)
        report, saved = run(ops, state)
        self.assertEqual((report.code, report.status), (0, "up"))
        self.assertEqual(report.message, "设置变化已验证：银行档案")
        self.assertEqual(ops.calls, ["open", "sql", "e2e", "close"])
        self.assertEqual(ops.e2e_args[0], ["--in-session", "--cases", ",".join(CASES)])
        self.assertEqual(ops.sql_db, ops.cfg.data_db)
        self.assertIn("DELETE FROM [AA_Agreement];", ops.sql[0])
        self.assertIn("INSERT INTO [AA_Agreement] ([cCode], [cName]) VALUES", ops.sql[0])
        self.assertIn("NULL", ops.sql[0])
        # 状态：新指纹，结果 pass；同一变化第二天不再重跑。
        self.assertEqual(saved[0]["accounts"][PROD]["parts"]["p-bank"], "h2")
        self.assertEqual(saved[0]["accounts"][PROD]["result"], "pass")
        again, _ = run(FakeOps(NEW_DATA), saved[0])
        self.assertEqual(again.message, "设置无变化")

    def test_changed_schema_part_needs_manual_sync(self) -> None:
        ops = FakeOps([OLD[0], part("p-view", "销售参照视图", "v2")], {"p-view": [schema_page()]})
        report, saved = run(ops, state_with(OLD))
        self.assertEqual((report.code, report.status), (1, "down"))
        self.assertEqual(report.message, "设置变化需人工同步：销售参照视图")
        self.assertEqual(ops.calls, [])
        self.assertEqual(saved[0]["accounts"][PROD]["result"], "manual")

    def test_data_and_schema_parts_mixed(self) -> None:
        parts = [part("p-bank", "银行档案", "h2"), part("p-view", "销售参照视图", "v2")]
        ops = FakeOps(parts, {"p-bank": [data_page()], "p-view": [schema_page()]})
        report, _ = run(ops, state_with(OLD))
        self.assertEqual(report.status, "down")
        self.assertEqual(report.message, "设置变化已验证：银行档案；需人工同步：销售参照视图")
        self.assertEqual(ops.calls, ["open", "sql", "e2e", "close"])

    def test_removed_part_is_manual(self) -> None:
        ops = FakeOps([OLD[0]])
        report, _ = run(ops, state_with(OLD))
        self.assertEqual(report.message, "设置变化需人工同步：p-view")

    def test_e2e_failure_pushes_down_and_still_restores(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.codes["e2e"] = 1
        ops.failed = ["sale_a", "sale_b"]
        report, saved = run(ops, state_with(OLD))
        self.assertEqual((report.code, report.status), (1, "down"))
        self.assertEqual(report.message, "设置变化验证未通过：银行档案；失败用例：sale_a、sale_b")
        self.assertEqual(ops.calls[-1], "close")
        self.assertEqual(saved[0]["accounts"][PROD]["result"], "fail")

    def test_open_error_pushes_down_without_close_or_state(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.codes["open"] = 1
        report, saved = run(ops, state_with(OLD))
        self.assertEqual(report.status, "down")
        self.assertIn("设置变化验证出错：银行档案", report.message)
        self.assertEqual(ops.calls, ["open"])
        self.assertEqual(saved, [])

    def test_sql_error_restores_and_keeps_state(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.codes["sql"] = 1
        report, saved = run(ops, state_with(OLD))
        self.assertEqual(report.status, "down")
        self.assertIn("复制设置到测试通道失败", report.message)
        self.assertEqual(ops.calls, ["open", "sql", "close"])
        self.assertEqual(saved, [])

    def test_e2e_not_started_is_error(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.codes["e2e"] = 2
        report, saved = run(ops, state_with(OLD))
        self.assertIn("回归没有跑起来", report.message)
        self.assertEqual((report.status, saved), ("down", []))

    def test_close_failure_is_reported_and_blocks_state(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.codes["close"] = 1
        report, saved = run(ops, state_with(OLD))
        self.assertIn("没有还原", report.message)
        self.assertEqual((report.status, saved), ("down", []))

    def test_exception_inside_session_still_closes_and_is_reported(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.raise_in_e2e = True
        report, saved = run(ops, state_with(OLD))
        self.assertEqual(ops.calls, ["open", "sql", "e2e", "close"])
        self.assertIn("同步或回归出错", report.message)
        self.assertEqual((report.status, saved), ("down", []))

    def test_close_failure_after_exception_is_not_swallowed(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.raise_in_e2e = True
        ops.codes["close"] = 1
        report, saved = run(ops, state_with(OLD))
        self.assertIn("没有还原，需人工执行 session close", report.message)
        self.assertEqual(saved, [])

    def test_open_timeout_still_tries_close(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops.codes["open"] = 124
        report, saved = run(ops, state_with(OLD))
        self.assertEqual(ops.calls, ["open", "close"])
        self.assertIn("已补做 close 还原", report.message)
        ops2 = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        ops2.codes.update({"open": 124, "close": 1})
        report2, _ = run(ops2, state_with(OLD))
        self.assertIn("补做 close 也失败，需人工执行 session close", report2.message)
        self.assertEqual(saved, [])

    def test_sigterm_during_open_still_closes_the_lane(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        real = ops.session

        def session(lane, args):
            if args[0] == "open":
                ops.calls.append("open")
                raise SystemExit(143)
            return real(lane, args)

        ops.session = session
        with self.assertRaises(SystemExit):
            run(ops, state_with(OLD))
        self.assertEqual(ops.calls, ["open", "close"])

    def test_sigterm_during_the_run_still_closes_the_lane(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})

        def interrupted(_lane, _args):
            ops.calls.append("e2e")
            raise SystemExit(143)

        ops.e2e = interrupted
        with self.assertRaises(SystemExit):
            run(ops, state_with(OLD))
        self.assertEqual(ops.calls, ["open", "sql", "e2e", "close"])

    def test_change_syncs_full_current_rows_of_every_copyable_part(self) -> None:
        parts = [part("p-bank", "银行档案", "h2"), part("p-agr", "收付款协议", "a1"), part("p-view", "销售参照视图", "v1")]
        old = [part("p-bank", "银行档案", "h1"), part("p-agr", "收付款协议", "a1"), part("p-view", "销售参照视图", "v1")]
        agr = {**data_page("SA_FieldExch"), "replace": "scope", "scope": [{"column": "cName", "values": ["x"]}]}
        ops = FakeOps(parts, {"p-bank": [data_page()], "p-agr": [agr]})
        report, saved = run(ops, state_with(old))
        self.assertEqual(report.message, "设置变化已验证：银行档案")
        # 没变化的可复制部分（协议）也整体同步；结构部分不同步；通道随后还原。
        self.assertEqual(sorted(ops.detail_calls), ["p-agr", "p-bank", "p-view"])
        self.assertEqual(ops.calls, ["open", "sql", "sql", "e2e", "close"])
        joined = "".join(ops.sql)
        self.assertIn("DELETE FROM [AA_Agreement];", joined)
        self.assertIn("DELETE FROM [SA_FieldExch] WHERE [cName] IN (", joined)

    def test_context_part_that_cannot_be_copied_makes_the_run_down(self) -> None:
        parts = [part("p-bank", "银行档案", "h2"), part("p-agr", "收付款协议", "a1")]
        old = [part("p-bank", "银行档案", "h1"), part("p-agr", "收付款协议", "a1")]
        # 白名单里的表变得不能复制：不是按设计，整轮 down 并写出部分名，不开通道、不更新状态。
        broken = {**data_page("AA_Agreement"), "copyable": False}
        ops = FakeOps(parts, {"p-bank": [data_page()], "p-agr": [broken]})
        report, saved = run(ops, state_with(old))
        self.assertEqual(report.status, "down")
        self.assertIn("「收付款协议」不能复制", report.message)
        self.assertNotIn("已验证", report.message)
        self.assertEqual((ops.calls, saved), ([], []))

    def test_pages_with_different_hashes_are_retried_once_then_down(self) -> None:
        pages = [{**data_page(), "hash": "a", "has_more": True, "total": 2, "rows": [["1", "a"]]},
                 {**data_page(), "hash": "b", "offset": 1, "total": 2, "rows": [["2", "b"]]}]
        ops = FakeOps(NEW_DATA, {"p-bank": pages})
        report, saved = run(ops, state_with(OLD))
        self.assertEqual(ops.detail_calls, ["p-bank", "p-bank"])
        self.assertIn("读取期间生产设置有改动", report.message)
        self.assertEqual((report.status, ops.calls, saved), ("down", [], []))

    def test_pages_that_settle_on_the_retry_are_used(self) -> None:
        bad = [{**data_page(), "hash": "a", "has_more": True, "total": 2, "rows": [["1", "a"]]},
               {**data_page(), "hash": "b", "offset": 1, "total": 2, "rows": [["2", "b"]]}]
        good = [{**data_page(), "hash": "c"}]
        ops = FakeOps(NEW_DATA, {"p-bank": bad})
        reads = [bad, good]
        plain = ops.detail

        def detail(account, part_id):
            return reads.pop(0) if part_id == "p-bank" and reads else plain(account, part_id)

        ops.detail = detail
        report, _ = run(ops, state_with(OLD))
        self.assertEqual((report.status, reads), ("up", []))

    def test_schema_only_change_does_not_open_a_lane_or_read_context(self) -> None:
        parts = [part("p-bank", "银行档案", "h1"), part("p-view", "销售参照视图", "v2")]
        ops = FakeOps(parts, {"p-view": [schema_page()]})
        run(ops, state_with(OLD))
        self.assertEqual((ops.calls, ops.detail_calls), ([], ["p-view"]))

    def test_manual_part_stays_down_until_acknowledged(self) -> None:
        parts = [OLD[0], part("p-view", "销售参照视图", "v2")]
        first, saved = run(FakeOps(parts, {"p-view": [schema_page()]}), state_with(OLD))
        self.assertEqual(first.message, "设置变化需人工同步：销售参照视图")
        self.assertEqual(saved[0]["accounts"][PROD]["manual"], ["销售参照视图"])
        # 第二天没有新变化：仍然 down，直到人工同步后 ack。
        second, resaved = run(FakeOps(parts), saved[0])
        self.assertEqual((second.code, second.status), (1, "down"))
        self.assertIn("仍有需人工同步的部分：销售参照视图", second.message)
        self.assertEqual(resaved, [])
        self.assertEqual(wconf.acknowledge(saved[0], "009"), [])
        self.assertEqual(wconf.acknowledge(saved[0]), [PROD])
        third, _ = run(FakeOps(parts), saved[0])
        self.assertEqual((third.status, third.message), ("up", "设置无变化"))

    def test_pending_manual_survives_a_later_verified_change(self) -> None:
        state = state_with(OLD)
        state["accounts"][PROD]["manual"] = ["销售参照视图"]
        report, saved = run(FakeOps(NEW_DATA, {"p-bank": [data_page()]}), state)
        self.assertEqual((report.status, saved[0]["accounts"][PROD]["manual"]), ("down", ["销售参照视图"]))
        self.assertIn("设置变化已验证：银行档案；仍有需人工同步的部分：销售参照视图", report.message)

    def test_fingerprint_read_error_is_down_and_state_untouched(self) -> None:
        ops = FakeOps(OLD)
        ops.fingerprint_error = True
        report, saved = run(ops, state_with(OLD))
        self.assertEqual((report.code, report.status), (1, "down"))
        self.assertIn("读取设置指纹失败", report.message)
        self.assertEqual(saved, [])

    def test_detail_read_error_is_down(self) -> None:
        ops = FakeOps(NEW_DATA, {})
        report, saved = run(ops, state_with(OLD))
        self.assertEqual(report.status, "down")
        self.assertIn("设置变化验证出错", report.message)
        self.assertEqual((ops.calls, saved), ([], []))

    def test_daytime_refused_without_flag(self) -> None:
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        report, saved = run(ops, state_with(OLD), now=DAY)
        self.assertEqual(report.code, 2)
        self.assertIn("业务时间", report.message)
        self.assertEqual((ops.calls, saved), ([], []))
        allowed, _ = run(ops, state_with(OLD), flags=watch.Flags(allow_daytime=True), now=DAY)
        self.assertEqual(allowed.status, "up")
        self.assertIn("--allow-daytime", ops.e2e_args[0])

    def test_daytime_does_not_block_unchanged_run(self) -> None:
        report, _ = run(FakeOps(OLD), state_with(OLD), now=DAY)
        self.assertEqual((report.code, report.message), (0, "设置无变化"))

    def test_lane_must_not_be_the_watched_account(self) -> None:
        cfg = support.lane_config("802")
        bad = FakeOps(NEW_DATA, {"p-bank": [data_page()]}, cfg=cfg)
        wc = conf(accounts={"802": {"bridge_url": "http://192.0.2.20:18089/u8co", "secret_file": "/s", "lanes": ["/l.json"]}})
        state = {"accounts": {"802": {"parts": {"p-bank": "h1", "p-view": "v1"}}}}
        report, saved = run(bad, state, wc)
        self.assertIn("通道配置不合格", report.message)
        self.assertEqual((bad.calls, saved), ([], []))

    def test_dry_run_lists_changes_without_lane_or_state(self) -> None:
        parts = [part("p-bank", "银行档案", "h2"), part("p-view", "销售参照视图", "v2")]
        ops = FakeOps(parts, {"p-bank": [data_page()], "p-view": [schema_page()]})
        report, saved = run(ops, state_with(OLD), flags=watch.Flags(dry_run=True))
        self.assertEqual(report.code, 0)
        self.assertIn("  可复制：银行档案", report.lines)
        self.assertIn("  需人工同步：销售参照视图", report.lines)
        self.assertEqual((ops.calls, saved), ([], []))

    def test_two_lanes_run_one_after_another(self) -> None:
        wc = conf(accounts={PROD: {"bridge_url": "http://192.0.2.20:18089/u8co", "secret_file": "/s", "lanes": ["/a.json", "/b.json"]}})
        ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
        report, _ = run(ops, state_with(OLD), wc)
        self.assertEqual(ops.calls, ["open", "sql", "e2e", "close"] * 2)
        self.assertEqual(report.status, "up")


class DiffTests(unittest.TestCase):
    def test_diff_parts(self) -> None:
        old = {"a": "1", "b": "1", "gone": "1"}
        parts = [part("a", "A", "1"), part("b", "B", "2"), part("c", "C", "1")]
        changes = watch.diff_parts(old, parts)
        self.assertEqual([(c.part, c.kind) for c in changes], [("b", "changed"), ("c", "new"), ("gone", "removed")])

    def test_names_caps_long_lists(self) -> None:
        self.assertEqual(watch.names(["a", "b"]), "a、b")
        self.assertEqual(watch.names(["a", "b", "c", "d"]), "a、b、c 等 4 项")

    def test_check_parts_rejects_bad_shapes(self) -> None:
        with self.assertRaises(RuntimeError):
            check_parts({"acc": "002", "parts": [part("a", "A", "1")]}, PROD)
        with self.assertRaises(RuntimeError):
            check_parts({"acc": PROD, "parts": [part("a", "A", "1"), part("a", "A", "2")]}, PROD)
        with self.assertRaises(RuntimeError):
            check_parts({"acc": PROD, "parts": [{"part": "a", "label": "A"}]}, PROD)
        self.assertEqual(len(check_parts({"acc": PROD, "parts": [part("a", "A", "1")]}, PROD)), 1)

    def test_check_parts_reports_failed_parts_and_takes_the_shared_summary(self) -> None:
        with self.assertRaisesRegex(RuntimeError, "分块读取失败：本单位开户银行"):
            check_parts({**fixture()["summary"], "acc": PROD}, PROD)
        ok = {"acc": PROD, "parts": [fixture()["summary"]["parts"][0]]}
        self.assertEqual(check_parts(ok, PROD)[0]["part"], "aa-agreement")


class ConfTests(unittest.TestCase):
    def test_example_file_parses(self) -> None:
        path = Path(__file__).resolve().parents[1] / "settings-watch.example.json"
        parsed = wconf.load(path, known_names())
        self.assertTrue(parsed.accounts[0].lanes)

    def test_rejects_bad_config(self) -> None:
        base = {"accounts": {PROD: {"bridge_url": "http://h:1/u8co", "secret_file": "s", "lanes": ["l"]}}, "state_file": "x", "cases": [CASES[0]]}
        names = known_names()
        for change, text in (
            ({"cases": ["no_such_case"]}, "未知用例"),
            ({"cases": []}, "非空"),
            ({"typo": 1}, "不认识的键"),
            ({"state_file": ""}, "state_file"),
            ({"accounts": {"12": base["accounts"][PROD]}}, "3 位账套号"),
            ({"kuma_push_url": "ftp://x"}, "kuma_push_url"),
            ({"watchdog_min": 500}, "watchdog_min"),
        ):
            with self.subTest(text), self.assertRaisesRegex(ConfigError, text):
                wconf.parse({**base, **change}, names)
        with self.assertRaisesRegex(ConfigError, "不认识的键"):
            wconf.parse({**base, "accounts": {PROD: {**base["accounts"][PROD], "operator_file": "o"}}}, names)
        bad_acc = {PROD: {**base["accounts"][PROD], "lanes": ["l", "l"]}}
        with self.assertRaisesRegex(ConfigError, "重复"):
            wconf.parse({**base, "accounts": bad_acc}, names)
        with self.assertRaisesRegex(ConfigError, "bridge_url"):
            wconf.parse({**base, "accounts": {PROD: {**base["accounts"][PROD], "bridge_url": "http://h/x"}}}, names)

    def test_lane_problem(self) -> None:
        cfg = support.lane_config("802")
        self.assertEqual(wconf.lane_problem("001", cfg), "")
        self.assertIn("denied", wconf.lane_problem("009", cfg))
        self.assertIn("相同", wconf.lane_problem("802", cfg))

    def test_state_roundtrip_is_atomic_and_private(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "sub" / "state.json"
            self.assertEqual(wconf.load_state(path), {"accounts": {}})
            wconf.save_state(path, {"accounts": {PROD: {"parts": {"a": "1"}}}})
            self.assertEqual(wconf.load_state(path)["accounts"][PROD]["parts"], {"a": "1"})
            self.assertEqual(stat.S_IMODE(path.stat().st_mode), 0o600)
            self.assertEqual([p.name for p in path.parent.iterdir()], ["state.json"])
            path.write_text("[]", encoding="utf-8")
            with self.assertRaises(ConfigError):
                wconf.load_state(path)


class MainTests(unittest.TestCase):
    def _config(self, tmp: str, push_url: str = "") -> Path:
        data = {
            "accounts": {PROD: {"bridge_url": "http://192.0.2.20:18089/u8co", "secret_file": "/s", "lanes": ["/lanes/802.json"]}},
            "state_file": str(Path(tmp) / "state.json"),
            "cases": list(CASES),
        }
        if push_url:
            data["kuma_push_url"] = push_url
        path = Path(tmp) / "watch.json"
        path.write_text(json.dumps(data), encoding="utf-8")
        return path

    def _main(self, argv: list[str], ops: FakeOps, now=NIGHT) -> tuple[int, str]:
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = watch.main(argv, ops=ops, now=now)
        return code, out.getvalue()

    def test_run_pushes_and_updates_state_file(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = self._config(tmp, "http://kuma.example.com/api/push/token?status=up&msg=OK&ping=")
            state_path = Path(tmp) / "state.json"
            with mock.patch.object(watch, "push", return_value="") as pushed:
                code, _ = self._main(["run", "--config", str(cfg)], FakeOps(OLD))
                self.assertEqual(code, 0)
                pushed.assert_called_with("http://kuma.example.com/api/push/token?status=up&msg=OK&ping=", "up", "已记录设置基线")
                ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
                ops.codes["e2e"] = 1
                code, _ = self._main(["run", "--config", str(cfg)], ops)
                self.assertEqual(code, 1)
                self.assertEqual(pushed.call_args.args[1], "down")
            self.assertEqual(json.loads(state_path.read_text())["accounts"][PROD]["result"], "fail")

    def test_push_failure_gives_nonzero_exit(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = self._config(tmp, "http://kuma.example.com/api/push/token")
            with mock.patch.object(watch, "push", return_value="推送失败：URLError"):
                code, _ = self._main(["run", "--config", str(cfg)], FakeOps(OLD))
            self.assertEqual(code, 1)

    def test_dry_run_and_refusal_do_not_push(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = self._config(tmp, "http://kuma.example.com/api/push/token")
            Path(tmp, "state.json").write_text(json.dumps(state_with(OLD)), encoding="utf-8")
            with mock.patch.object(watch, "push") as pushed:
                ops = FakeOps(NEW_DATA, {"p-bank": [data_page()]})
                code, text = self._main(["run", "--config", str(cfg), "--dry-run"], ops)
                self.assertEqual(code, 0)
                self.assertIn("可复制：银行档案", text)
                code, _ = self._main(["run", "--config", str(cfg)], ops, now=DAY)
                self.assertEqual(code, 2)
                pushed.assert_not_called()

    def test_status_command(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = self._config(tmp)
            code, text = self._main(["status", "--config", str(cfg)], FakeOps(OLD))
            self.assertEqual(code, 0)
            self.assertIn("还没有基线", text)
            self.assertIn("配置合格", text)

    def test_ack_clears_pending_manual_and_status_shows_it(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = self._config(tmp)
            state = state_with(OLD)
            state["accounts"][PROD]["manual"] = ["销售参照视图"]
            path = Path(tmp) / "state.json"
            path.write_text(json.dumps(state), encoding="utf-8")
            _code, text = self._main(["status", "--config", str(cfg)], FakeOps(OLD))
            self.assertIn("待人工同步：销售参照视图", text)
            code, text = self._main(["ack", "--config", str(cfg)], FakeOps(OLD))
            self.assertEqual((code, text.strip()), (0, "已确认账套：" + PROD))
            self.assertEqual(json.loads(path.read_text())["accounts"][PROD]["manual"], [])
            self.assertEqual(self._main(["ack", "--config", str(cfg)], FakeOps(OLD))[1].strip(), "没有待确认的人工同步")

    def test_sigterm_becomes_system_exit_so_the_lane_is_restored(self) -> None:
        with self.assertRaises(SystemExit) as caught:
            watch._terminate(15, None)
        self.assertEqual(caught.exception.code, 143)

    def test_missing_config_is_exit_2(self) -> None:
        code, text = self._main(["run", "--config", "/nonexistent/watch.json"], FakeOps(OLD))
        self.assertEqual(code, 2)
        self.assertIn("没有监视配置文件", text)

    def test_second_instance_is_refused(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = self._config(tmp)
            with watch.single_instance(str(Path(tmp) / "state.json")):
                code, text = self._main(["run", "--config", str(cfg)], FakeOps(OLD))
            self.assertEqual(code, 2)
            self.assertIn("已有一次设置监视在运行", text)


class SyncTests(unittest.TestCase):
    def test_literal(self) -> None:
        self.assertEqual(sync.literal(None), "NULL")
        self.assertEqual(sync.literal(True), "1")
        self.assertEqual(sync.literal(7), "7")
        self.assertEqual(sync.literal(1.5), "1.5")
        self.assertEqual(sync.literal(""), "N''")
        self.assertEqual(sync.literal("a"), "CAST(0x6100 AS NVARCHAR(MAX))")
        # 守卫会拒绝的单词、引号和注释符都只出现在十六进制里。
        text = sync.literal("exec 'x' -- use")
        self.assertRegex(text, r"^CAST\(0x[0-9A-F]+ AS NVARCHAR\(MAX\)\)\Z")
        for bad in (float("nan"), [1], {"a": 1}):
            with self.assertRaises(ValueError):
                sync.literal(bad)

    def test_quote_rejects_unsafe_identifiers(self) -> None:
        self.assertEqual(sync.quote("cBankCode"), "[cBankCode]")
        for bad in ("a b", "a]; DROP", "1a", "", None):
            with self.assertRaises(ValueError):
                sync.quote(bad)

    def _table(self, **item) -> sync.Table:
        base = {**fixture()["key_page"], **item}
        tables, problem = sync.parse_detail([base])
        self.assertEqual(problem, "")
        return tables[0]

    def test_shared_fixture_pages_parse(self) -> None:
        doc = fixture()
        scoped, problem = sync.parse_detail([doc["scoped_page"]])
        self.assertEqual((problem, scoped[0].name, scoped[0].replace, scoped[0].identity), ("", "SA_FieldExch", "scope", "id"))
        self.assertEqual((scoped[0].scope, scoped[0].key, len(scoped[0].rows)), ([{"column": "ckey", "values": ["demo-key"]}], ["id"], 2))
        keyed, problem = sync.parse_detail([doc["key_page"]])
        self.assertEqual((problem, keyed[0].name, keyed[0].replace, keyed[0].key), ("", "AccInformation", "key", ["cSysID", "cName"]))
        schema, problem = sync.parse_detail([doc["schema_page"]])
        self.assertEqual(schema, [])
        self.assertIn("结构", problem)

    def test_fixture_pages_become_sql(self) -> None:
        doc = fixture()
        (scoped,) = sync.parse_detail([doc["scoped_page"]])[0]
        batch = sync.table_batches(scoped)[0]
        self.assertIn("DELETE FROM [SA_FieldExch] WHERE [ckey] IN (", batch)
        self.assertIn("SET IDENTITY_INSERT [SA_FieldExch] ON", batch)
        self.assertIn("INSERT INTO [SA_FieldExch] ([id], [ckey], [sourcefld], [targetfld], [coption], [cellcheck], [cmemo]) VALUES", batch)
        (keyed,) = sync.parse_detail([doc["key_page"]])[0]
        self.assertIn("DELETE FROM [AccInformation] WHERE ([cSysID] = CAST(", sync.table_batches(keyed)[0])

    def test_key_mode_deletes_by_key_then_inserts(self) -> None:
        table = self._table(rows=[["SA", "opt", "1"], ["AR", "opt", None]], columns=["cSysID", "cName", "cValue"], total=2)
        batch = sync.table_batches(table)[0]
        self.assertIn("DELETE FROM [AccInformation] WHERE ([cSysID] = CAST(", batch)
        self.assertIn(") OR (", batch)
        self.assertIn("INSERT INTO [AccInformation]", batch)
        self.assertTrue(batch.startswith("SET XACT_ABORT ON;\nBEGIN TRAN;"))
        self.assertTrue(batch.endswith("COMMIT;\n"))
        self.assertLess(batch.index("DELETE"), batch.index("INSERT"))

    def test_scope_mode_and_null_key(self) -> None:
        table = self._table(replace="scope", scope=[{"column": "cSysID", "values": ["SA", "AR"]}])
        self.assertIn("WHERE [cSysID] IN (", sync.table_batches(table)[0])
        keyed = self._table(key=["cValue"], rows=[["SA", "b", None]], total=1)
        self.assertIn("[cValue] IS NULL", sync.table_batches(keyed)[0])

    def test_whole_table_replace_only_for_allowed_tables(self) -> None:
        agreement = self._table(**data_page("AA_Agreement"))
        self.assertIn("DELETE FROM [AA_Agreement];", sync.table_batches(agreement)[0])
        _tables, problem = sync.parse_detail([{**data_page("AccInformation"), "replace": "table"}])
        self.assertIn("不允许整表替换", problem)
        _tables, problem = sync.parse_detail([{**data_page("Bank")}])
        self.assertIn("不能复制", problem)

    def test_missing_key_or_scope_is_manual(self) -> None:
        self.assertIn("缺少 key", sync.parse_detail([{**fixture()["key_page"], "key": []}])[1])
        self.assertIn("缺少 scope", sync.parse_detail([{**fixture()["scoped_page"], "scope": []}])[1])

    def test_identity_insert_wraps_statements(self) -> None:
        table = self._table(table="voucheritems_base", columns=["AutoId", "field"], rows=[[1, "f"]], replace="scope", total=1,
                            scope=[{"column": "AutoId", "values": [1]}], identity="AutoId", key=["AutoId"])
        batch = sync.table_batches(table)[0]
        self.assertLess(batch.index("IDENTITY_INSERT [voucheritems_base] ON"), batch.index("INSERT INTO"))
        self.assertIn("IDENTITY_INSERT [voucheritems_base] OFF", batch)

    def test_scope_key_and_identity_names_follow_the_column_list_case(self) -> None:
        page = {**fixture()["scoped_page"], "columns": ["ID", "CKey", "sourcefld", "targetfld", "coption", "cellcheck", "cmemo"],
                "key": ["id"], "identity": "id", "scope": [{"column": "ckey", "values": ["demo-key"]}]}
        (table,), problem = sync.parse_detail([page])
        self.assertEqual((problem, table.key, table.identity, table.scope[0]["column"]), ("", ["ID"], "ID", "CKey"))
        self.assertIn("DELETE FROM [SA_FieldExch] WHERE [CKey] IN (", sync.table_batches(table)[0])
        self.assertIn("不在列清单", sync.parse_detail([{**page, "scope": [{"column": "nope", "values": [1]}]}])[1])

    def test_identity_values_are_deleted_before_insert(self) -> None:
        (scoped,) = sync.parse_detail([fixture()["scoped_page"]])[0]
        stmts = sync.delete_statements(scoped)
        self.assertEqual(len(stmts), 2)
        self.assertTrue(stmts[1].startswith("DELETE FROM [SA_FieldExch] WHERE [id] IN ("))
        self.assertEqual(stmts[1].count("CAST(0x"), 2)
        plain = self._table(replace="scope", scope=[{"column": "cSysID", "values": ["SA"]}])
        self.assertEqual(len(sync.delete_statements(plain)), 1)

    def test_default_template_pointer_part_is_copyable(self) -> None:
        page = {**data_page("vouchers"), "replace": "scope", "scope": [{"column": "cName", "values": ["x"]}]}
        self.assertEqual(sync.parse_detail([page])[1], "")

    def test_by_design_covers_structure_and_unlisted_tables_only(self) -> None:
        self.assertTrue(sync.by_design([schema_page()]))
        self.assertTrue(sync.by_design([{**data_page("Bank"), "copyable": False}]))
        self.assertFalse(sync.by_design([{**data_page("AA_Agreement"), "copyable": False}]))
        self.assertFalse(sync.by_design([data_page()]))

    def test_large_tables_split_into_batches(self) -> None:
        rows = [["B" + str(i), "名称" * 50] for i in range(600)]
        table = self._table(**data_page("AA_Agreement"))
        table.rows = rows
        batches = sync.table_batches(table)
        self.assertGreater(len(batches), 1)
        self.assertTrue(all(len(b) < sync.BATCH_CHARS + 1000 for b in batches))
        self.assertEqual(sum(b.count("INSERT INTO") for b in batches), 6)
        self.assertEqual(sum(b.count("DELETE FROM") for b in batches), 1)

    def test_pages_are_merged_and_checked_for_completeness(self) -> None:
        one = {**data_page(), "rows": [["1", "a"]], "has_more": True, "total": 2}
        two = {**data_page(), "rows": [["2", "b"]], "offset": 1, "has_more": False, "total": 2}
        tables, problem = sync.parse_detail([one, two])
        self.assertEqual((problem, len(tables), len(tables[0].rows)), ("", 1, 2))
        self.assertIn("不完整", sync.parse_detail([one])[1])
        self.assertIn("不完整", sync.parse_detail([{**two, "total": 3}])[1])
        self.assertIn("不一致", sync.parse_detail([one, {**two, "columns": ["cCode", "other"]}])[1])

    def test_manual_reasons(self) -> None:
        good = data_page()
        cases = {
            "结构": {**good, "copyable": False},
            "不能复制": {**good, "table": "sale_RefSOVouch_T"},
            "列清单": {**good, "rows": [["1", "2", "3"]]},
            "不完整": {**good, "columns": []},
            "标识符": {**good, "columns": ["a b", "c"]},
            "不在列清单": {**good, "key": ["nope"]},
            "库": {**good, "db": "other"},
            "格式": "not a page",
        }
        for word, page in cases.items():
            tables, problem = sync.parse_detail([page])
            with self.subTest(word):
                self.assertEqual(tables, [])
                self.assertTrue(problem)
        self.assertEqual(sync.parse_detail([])[0], [])


class LiveOpsTests(unittest.TestCase):
    def test_detail_pages_until_has_more_is_false(self) -> None:
        seen: list[dict | None] = []
        pages = [
            {**data_page(), "rows": [["1", "a"]] * 500, "has_more": True, "total": 501},
            {**data_page(), "rows": [["2", "b"]], "offset": 500, "has_more": False, "total": 501},
        ]

        def fake_get(_self, _acc, detail):
            seen.append(detail)
            return pages[len(seen) - 1]

        account = conf().accounts[0]
        with mock.patch.object(LiveOps, "_get", fake_get):
            got = LiveOps().detail(account, "aa-agreement")
        self.assertEqual(got, pages)
        self.assertEqual(seen[0], {"detail": True, "part": "aa-agreement", "offset": 0, "limit": 500})
        self.assertEqual(seen[1]["offset"], 500)

    def test_reads_use_the_signed_get_without_operator_credentials(self) -> None:
        account = conf().accounts[0]
        calls: list[tuple] = []

        class FakeClient:
            def settings_fingerprint(self, acc, detail=None):
                calls.append((acc, detail))
                return {"acc": acc, "parts": [part("a", "A", "1")]}

        ops = LiveOps()
        with mock.patch.object(LiveOps, "_client", lambda _self, _account: FakeClient()):
            self.assertEqual(ops.fingerprint(account)[0]["part"], "a")
        self.assertEqual(calls, [(PROD, None)])
        self.assertFalse(hasattr(account, "operator_file"))


if __name__ == "__main__":
    unittest.main()
