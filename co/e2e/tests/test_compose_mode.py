"""组合模式（--compose / --compose-negative）：拆装、准入过滤、回滚证明、运行判定与 CLI。不连服务器。"""

from __future__ import annotations

import contextlib
import io
import json
import sys
import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_errors import (
    U8CoAccountNotAllowed,
    U8CoBadRequest,
    U8CoError,
    U8CoRejected,
    U8CoStateMismatch,
    error_from,
)
from co.e2e import engine, multi, multi_report, report, run_e2e, suite
from co.e2e.compose_checksum import checksums_sql, diff_snapshots, parse_table_name, row_counts_sql
from co.e2e.compose_mode import ComposeClient, raw_call
from co.e2e.compose_registry import (
    COMPOSE_ROUTE,
    ComposeRegistry,
    FAIL_CODE,
    FAIL_PATH,
    PROBE_PATH,
    classify_write,
    unwrap_error,
    unwrap_ok,
    unwrap_step_error,
    wrap_fail_request,
    wrap_probe_request,
)
from co.e2e.compose_report import compose_verdict_problems, merge_compose_reports, render_compose_section, summarize_calls
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _sample_meta(gl_active: bool = True) -> dict:
    return {
        "ok": True,
        "features": {
            "compose": {
                "max_steps": 10,
                "max_ms": 20000,
                "routes": [
                    {"route": "vouchers/create", "admitted": True, "types": ["sale_order", "other_out"], "ops": ["create"], "reason": "单事务"},
                    {"route": "vouchers/verify", "admitted": True, "types": ["sale_order", "dispatch"], "ops": ["verify", "unverify"], "reason": "单事务"},
                    {"route": "vouchers/generate", "admitted": True, "when": "sale_out_no_lines", "with_lines": True, "types": ["dispatch", "sale_out"], "ops": ["generate"], "reason": "整单、按行"},
                    {"route": "gl/vouchers/void", "admitted": True, "when": "glStateViaService=false", "active": gl_active, "reason": "受控 SQL"},
                    {"route": "archives/create", "admitted": True, "types": ["project"], "reason": "受控 SQL"},
                    {"route": "sale-orders/verify", "admitted": False, "reason": "旧版路由"},
                    {"route": "archives/create", "admitted": False, "when": "eai_archive", "reason": "EAI 自提交"},
                ],
            }
        },
    }


def _env_fields(**extra: object) -> dict:
    base = {"acc": "801", "year": "2026", "operator": "op001", "password": "pw", "date": "2026-12-14"}
    base.update(extra)
    return base


def _ok_reply(doc_id: int = 91) -> tuple[int, dict]:
    return (200, {"ok": True, "steps": [{"path": PROBE_PATH, "result": {"ok": True}}, {"path": "vouchers/create", "result": {"ok": True, "id": doc_id}}]})


def _fail_reply(tables: list[str] | None = None) -> tuple[int, dict]:
    body: dict = {"ok": False, "code": FAIL_CODE, "message": "预期失败", "step": 1, "path": FAIL_PATH, "rolled_back": True}
    if tables is not None:
        body["detail"] = {"written_tables": tables}
    return 409, body


class FakeRawClient:
    """支持 call_raw 与 call 的假客户端，记录收到的全部桥调用。"""

    def __init__(self, raw_replies: list[tuple[int, dict]] | None = None, standalone_replies: list[object] | None = None) -> None:
        self.raw_replies = list(raw_replies or [])
        self.standalone_replies = list(standalone_replies or [])
        self.raw_calls: list[tuple[str, dict]] = []
        self.standalone_calls: list[tuple[str, dict]] = []

    def call_raw(self, route: str, fields: dict) -> tuple[int, dict]:
        self.raw_calls.append((route, json.loads(json.dumps(fields))))
        return self.raw_replies.pop(0)

    def call(self, route: str, fields: dict) -> dict:
        self.standalone_calls.append((route, json.loads(json.dumps(fields))))
        reply = self.standalone_replies.pop(0)
        if isinstance(reply, Exception):
            raise reply
        return reply


class RegistryAndWrapTests(unittest.TestCase):
    def test_admitted_and_excluded_filtering_uses_api_classifier(self) -> None:
        reg = ComposeRegistry.from_meta(_sample_meta(gl_active=True))
        self.assertTrue(reg.check("/v1/vouchers/create", {"type": "sale_order"})[0])
        self.assertTrue(reg.check("/v1/vouchers/verify", {"type": "sale_order", "action": "arap_verify"})[0])
        self.assertTrue(reg.check("/v1/vouchers/generate", {"type": "sale_out", "id": 1})[0])
        for extra in ({}, {"source_type": "sale_return"}):
            fields = {"type": "sale_out", "id": 1, "lines": [{"source_line_id": 1, "quantity": 1}], **extra}
            self.assertTrue(reg.check("/v1/vouchers/generate", fields)[0])
        self.assertTrue(reg.check("/v1/gl/vouchers/void", {})[0])
        self.assertTrue(reg.check("/v1/archives/create", {"archive": "project"})[0])
        self.assertFalse(reg.check("/v1/archives/create", {"archive": "customer"})[0])
        self.assertEqual(classify_write("/v1/archives/create", {"archive": "fa_card"}), ("archives/create", "fa_card", "create"))
        self.assertFalse(reg.check("/v1/sale-orders/verify", {"action": "verify"})[0])
        self.assertFalse(reg.check("/v1/vouchers/load", {"type": "sale_order", "id": 1})[0])
        self.assertFalse(reg.check("/v1/transactions", {"steps": []})[0])
        self.assertFalse(ComposeRegistry.from_meta(_sample_meta(gl_active=False)).check("/v1/gl/vouchers/void", {})[0])

    def test_wrap_probe_and_fail_requests(self) -> None:
        fields = _env_fields(type="sale_order", head={"cMemo": "x"}, lines=[], dry_run=True, idempotency_key="idem-1")
        wrapped = wrap_probe_request("/v1/vouchers/create", fields)
        self.assertTrue(wrapped["dry_run"])
        self.assertEqual(wrapped["idempotency_key"], "idem-1")
        self.assertEqual([step["path"] for step in wrapped["steps"]], [PROBE_PATH, "vouchers/create"])
        step_body = wrapped["steps"][1]["body"]
        for forbidden in ("acc", "year", "operator", "password", "date", "dry_run", "idempotency_key"):
            self.assertNotIn(forbidden, step_body)
        fail_req = wrap_fail_request("/v1/vouchers/create", fields)
        self.assertFalse(fail_req["dry_run"])
        self.assertNotIn("idempotency_key", fail_req)
        self.assertEqual([step["path"] for step in fail_req["steps"]], ["vouchers/create", FAIL_PATH])

    def test_error_from_and_unwrap_step_errors(self) -> None:
        ok = {"ok": True, "steps": [{"path": PROBE_PATH, "result": {"ok": True}}, {"path": "vouchers/create", "result": {"ok": True, "id": 77}}]}
        self.assertEqual(unwrap_ok(ok, 1), {"ok": True, "id": 77})
        err_body = {
            "ok": False, "code": "state_mismatch", "message": "单据已审核", "field": "action", "hint": "先弃审",
            "detail": {"current": {"verified": True}}, "step": 1, "path": "vouchers/verify", "rolled_back": True,
        }
        raw_err = error_from(409, err_body)
        self.assertEqual((raw_err.step, raw_err.path, raw_err.rolled_back), (1, "vouchers/verify", True))
        err = unwrap_error(409, err_body)
        self.assertIsInstance(err, U8CoStateMismatch)
        self.assertEqual((err.step, err.path, err.rolled_back), (None, "", None))
        # raw_call 经普通 call() 路径能保留 step/path/rolled_back。
        fake = SimpleNamespace(call=lambda _r, _f: (_ for _ in ()).throw(raw_err))
        st, pl = raw_call(fake, COMPOSE_ROUTE, {})
        self.assertEqual((st, pl["step"], pl["path"], pl["rolled_back"]), (409, 1, "vouchers/verify", True))
        # 探针错误（step==0）与外层包装错误转为 500 compose_wrapper_error；信封等价错误按原错误放行。
        probe_err, probe_stage = unwrap_step_error(403, {"code": "read_only", "message": "只读", "step": 0})
        self.assertEqual((probe_err.status, probe_err.code, probe_stage), (500, "compose_wrapper_error", "probe"))
        wrap_err, wrap_stage = unwrap_step_error(400, {"code": "not_composable", "message": "不支持"})
        self.assertEqual((wrap_err.status, wrap_err.code, wrap_stage), (500, "compose_wrapper_error", "wrapper"))
        env_err, env_stage = unwrap_step_error(403, {"code": "account_not_allowed", "message": "拒绝"})
        self.assertIsInstance(env_err, U8CoAccountNotAllowed)
        self.assertEqual(env_stage, "envelope")


class ComposeClientTests(unittest.TestCase):
    def setUp(self) -> None:
        self.reg = ComposeRegistry.from_meta(_sample_meta())

    def test_wraps_admitted_and_sends_dry_keyed_reads_standalone(self) -> None:
        fake = FakeRawClient(
            raw_replies=[_ok_reply(91)],
            standalone_replies=[{"ok": True, "dry_run": True}, {"ok": True, "id": 92}, {"ok": True, "head": {}}, {"ok": True, "verified": True}],
        )
        client = ComposeClient(fake, self.reg, negative=False)
        client.set_step("sale-create", 1, 200, "")
        self.assertEqual(client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[])), {"ok": True, "id": 91})
        # 预演写与带幂等键写独立发送，计为非组合；读路由不入 calls 只记 read_calls。
        self.assertEqual(client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[], dry_run=True)), {"ok": True, "dry_run": True})
        self.assertEqual(client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[], idempotency_key="k1")), {"ok": True, "id": 92})
        self.assertEqual(client.call("/v1/vouchers/load", _env_fields(type="sale_order", id=91)), {"ok": True, "head": {}})
        self.assertEqual(client.call("/v1/sale-orders/verify", _env_fields(id=91, action="verify")), {"ok": True, "verified": True})
        self.assertEqual(len(fake.raw_calls), 1)
        self.assertEqual(len(fake.standalone_calls), 4)
        rep = client.build_report()
        self.assertEqual(rep["read_calls"], 1)
        self.assertEqual([row["composite"] for row in rep["calls"]], [True, False, False, False])
        self.assertIn("预演", rep["calls"][1]["reason"])
        self.assertIn("幂等键", rep["calls"][2]["reason"])

    def test_probe_error_reported_as_wrapper_mismatch_not_step_error(self) -> None:
        probe_fail = (403, {"ok": False, "code": "read_only", "message": "只读账套", "step": 0, "path": PROBE_PATH, "rolled_back": True})
        client = ComposeClient(FakeRawClient(raw_replies=[probe_fail]), self.reg, negative=False)
        client.set_step("ro-case", 1, 403, "read_only")
        with self.assertRaises(U8CoError) as caught:
            client.call("/v1/vouchers/verify", _env_fields(type="sale_order", id=5, action="verify"))
        self.assertEqual((caught.exception.status, caught.exception.code), (500, "compose_wrapper_error"))
        row = client.build_report()["calls"][0]
        self.assertTrue(row["code_mismatch"])
        self.assertEqual(row["stage"], "probe")

    def test_error_mismatch_and_mark_step_failed_no_inflation(self) -> None:
        e1 = (409, {"ok": False, "code": "state_mismatch", "message": "已审", "step": 1, "path": "vouchers/verify", "rolled_back": True})
        e2 = (409, {"ok": False, "code": "u8_rejected", "message": "拒", "step": 1, "path": "vouchers/verify", "rolled_back": True})
        client = ComposeClient(FakeRawClient(raw_replies=[e1, e2, e1]), self.reg, negative=False)
        client.set_step("c1", 1, 409, "state_mismatch")
        with self.assertRaises(U8CoStateMismatch):
            client.call("/v1/vouchers/verify", _env_fields(type="sale_order", id=5, action="verify"))
        client.set_step("c2", 1, 409, "state_mismatch")
        with self.assertRaises(U8CoRejected):
            client.call("/v1/vouchers/verify", _env_fields(type="sale_order", id=5, action="verify"))
        # 自定义步骤里预期的 409 随后若因 SQL 断言失败，mark_step_failed 不应把该 409 误标为码不符。
        client.set_step("c3", 1, None, "")
        with self.assertRaises(U8CoStateMismatch):
            client.call("/v1/vouchers/verify", _env_fields(type="sale_order", id=5, action="verify"))
        client.mark_step_failed("c3", 1, "SQL 余额断言不符")
        rep = client.build_report()
        self.assertEqual([row["code_mismatch"] for row in rep["calls"]], [False, True, False])


class NegativePassTests(unittest.TestCase):
    def setUp(self) -> None:
        self.reg = ComposeRegistry.from_meta(_sample_meta())

    def test_pass1_and_pass2_identical_then_commits_compose(self) -> None:
        fake = FakeRawClient(raw_replies=[_fail_reply(["dbo.SO_SOMain"]), _fail_reply(["dbo.SO_SOMain"]), _ok_reply(12)])
        sql_log: list[str] = []

        def fake_sql(query: str, label: str) -> str:
            self.assertEqual(sql_block_reason(query), "", query)
            sql_log.append(label)
            return "ROW:dbo.SO_SOMain|100\n" if label == "compose-rows" else "ROW:dbo.SO_SOMain|100|42\n"

        client = ComposeClient(fake, self.reg, negative=True, sql_exec=fake_sql, row_cap=2_000_000)
        client.set_step("sale-create", 1, 200, "")
        self.assertEqual(client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[])), {"ok": True, "id": 12})
        self.assertEqual(sql_log, ["compose-rows", "compose-neg-before", "compose-neg-after"])
        self.assertTrue(client.build_report()["calls"][0]["negative_ok"])

    def test_missing_empty_unfound_or_overcap_tables_fail_rollback_unproven(self) -> None:
        cases = [
            (_fail_reply(None), lambda _q, _l: ""),
            (_fail_reply([]), lambda _q, _l: ""),
            (_fail_reply(["dbo.MissingTbl"]), lambda _q, _l: ""),
            (_fail_reply(["dbo.BigLog"]), lambda _q, _l: "ROW:dbo.BigLog|2500000\n"),
        ]
        for reply, sql_fn in cases:
            client = ComposeClient(FakeRawClient(raw_replies=[reply]), self.reg, negative=True, sql_exec=sql_fn, row_cap=2_000_000)
            client.set_step("sale-create", 1, 200, "")
            with self.assertRaises(U8CoError) as caught:
                client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[]))
            self.assertEqual(caught.exception.code, "rollback_unproven")
            rep = client.build_report()
            self.assertIsNone(rep["calls"][0]["negative_ok"])
            self.assertEqual(rep["summary"][0]["negative_unproven"], 1)
            self.assertTrue(compose_verdict_problems(rep))

    def test_raised_row_cap_allows_large_table_proof(self) -> None:
        fake = FakeRawClient(raw_replies=[_fail_reply(["dbo.BigLog"]), _fail_reply(["dbo.BigLog"]), _ok_reply(19)])
        snaps = iter(["ROW:dbo.BigLog|2500000\n", "ROW:dbo.BigLog|2500000|7\n", "ROW:dbo.BigLog|2500000|7\n"])
        client = ComposeClient(fake, self.reg, negative=True, sql_exec=lambda _q, _l: next(snaps), row_cap=3_000_000)
        client.set_step("sale-create", 1, 200, "")
        self.assertEqual(client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[])), {"ok": True, "id": 19})

    def test_pass2_checksum_diff_and_sql_error_fail(self) -> None:
        fake = FakeRawClient(raw_replies=[_fail_reply(["dbo.SO_SOMain"]), _fail_reply(["dbo.SO_SOMain"])])
        snaps = iter(["ROW:dbo.SO_SOMain|10\n", "ROW:dbo.SO_SOMain|10|111\n", "ROW:dbo.SO_SOMain|11|222\n"])
        client = ComposeClient(fake, self.reg, negative=True, sql_exec=lambda _q, _l: next(snaps))
        client.set_step("sale-create", 1, 200, "")
        with self.assertRaises(U8CoError) as caught:
            client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[]))
        self.assertEqual(caught.exception.code, "rollback_leak")
        self.assertTrue(compose_verdict_problems(client.build_report()))
        # SQL 通道抛 RuntimeError 转为 rollback_proof_failed 并记入报告，不炸穿运行。
        client2 = ComposeClient(FakeRawClient(raw_replies=[_fail_reply(["dbo.SO_SOMain"])]), self.reg, negative=True, sql_exec=lambda _q, _l: (_ for _ in ()).throw(RuntimeError("sql err")))
        client2.set_step("sale-create", 1, 200, "")
        with self.assertRaises(U8CoError) as err2:
            client2.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[]))
        self.assertEqual(err2.exception.code, "rollback_proof_failed")
        self.assertEqual(client2.build_report()["summary"][0]["negative_failures"], 1)

    def test_negative_skips_declared_refusal_and_sends_dry_keyed_standalone(self) -> None:
        bad = (400, {"ok": False, "code": "bad_request", "message": "坏字段", "step": 1, "path": "vouchers/create", "rolled_back": True})
        fake = FakeRawClient(raw_replies=[bad], standalone_replies=[{"ok": True, "dry_run": True}, {"ok": True, "id": 2}])
        client = ComposeClient(fake, self.reg, negative=True, sql_exec=lambda _q, _l: "")
        client.set_step("bad-case", 1, 400, "bad_request")
        with self.assertRaises(U8CoBadRequest):
            client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[]))
        client.set_step("dry-case", 1, 200, "")
        client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[], dry_run=True))
        client.call("/v1/vouchers/create", _env_fields(type="sale_order", head={}, lines=[], idempotency_key="rep-1"))
        self.assertEqual((len(fake.raw_calls), len(fake.standalone_calls)), (1, 2))

    def test_checksum_sql_guard_and_validation(self) -> None:
        self.assertEqual(parse_table_name("dbo.SO_SOMain"), ("dbo", "SO_SOMain"))
        with self.assertRaises(ValueError):
            parse_table_name("UFDATA_801.dbo.SO_SOMain")
        self.assertEqual(sql_block_reason(row_counts_sql([("dbo", "SO_SOMain")])), "")
        self.assertIn("WHERE t.object_id IN (OBJECT_ID(N'[dbo].[SO_SOMain]'))", row_counts_sql([("dbo", "SO_SOMain")]))
        self.assertEqual(sql_block_reason(checksums_sql([("dbo", "SO_SOMain")])), "")
        self.assertEqual(diff_snapshots({"dbo.A": (1, "9")}, {"dbo.A": (1, "9")}), [])
        self.assertTrue(diff_snapshots({"dbo.A": (1, "9")}, {"dbo.A": (2, "9")}))


class ReportVerdictAndCliTests(unittest.TestCase):
    def test_report_unchanged_off_and_suite_fails_run_on_compose_findings(self) -> None:
        base = {
            "dry_run": False, "failed": False, "snapshots_made": True, "reverted": True,
            "fingerprint_diff": [], "tests": [{"name": "健康", "status": "PASS", "detail": "ok"}], "reference": {}, "after": {},
        }
        plain = report.assemble(base)
        self.assertNotIn("compose", plain)
        self.assertNotIn("## 组合模式", report.render_markdown(plain))
        self.assertIsNone(merge_compose_reports([multi_report.LaneResult("main", "801", 0, plain)]))
        calls = [{"case": "c", "route": "vouchers/create", "type": "sale_order", "op": "create", "composite": True, "status": 500, "code": "rollback_leak", "code_mismatch": True, "negative_checked": True, "negative_ok": False, "rollback_leak": ["dbo.A"]}]
        comp = {"mode": "negative", "calls": calls, "summary": summarize_calls(calls), "read_calls": 3, "skipped_tables": []}
        md = report.render_markdown(report.assemble({**base, "compose": comp}))
        self.assertIn("## 组合模式", md)
        self.assertIn("只读/非写跳过调用：3 次", md)
        self.assertTrue(render_compose_section(comp))
        # suite._record_compose_verdict 在存在回滚泄漏或码不符时调用 ctx.fail，令退出码失败。
        reasons: list[str] = []
        ctx = SimpleNamespace(compose_mode="negative", compose_report=None, fail=reasons.append)
        suite._record_compose_verdict(ctx, SimpleNamespace(build_report=lambda: comp))
        self.assertTrue(any("组合回滚泄漏" in text for text in reasons))
        self.assertEqual(merge_compose_reports([multi_report.LaneResult("main", "801", 0, {**plain, "compose": comp})])["read_calls"], 3)

    def test_cli_flags_jobs_refusal_row_cap_and_apply_opts(self) -> None:
        self.assertEqual(multi.child_command(["health"], multi.Options()), [sys.executable, "-m", "co.e2e.run_e2e", "--cases", "health"])
        self.assertIn("--compose", multi.child_command(["health"], multi.Options(compose=True)))
        cmd_neg = multi.child_command(["health"], multi.Options(compose=True, compose_negative=True, compose_row_cap=5_000_000))
        self.assertIn("--compose-negative", cmd_neg)
        self.assertIn("5000000", cmd_neg)
        self.assertNotIn("--compose", cmd_neg)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(run_e2e.main(["--compose-negative", "--jobs", "2", run_e2e.daytime.FLAG]), 2)
            self.assertEqual(run_e2e.main(["--compose", "--compose-row-cap", "100", run_e2e.daytime.FLAG]), 2)
            self.assertEqual(run_e2e.main(["--compose-negative", "--compose-row-cap", "0", run_e2e.daytime.FLAG]), 2)
        with mock.patch("co.e2e.run_e2e.run", return_value=0) as called:
            code = run_e2e.main(["--cases", "health", "--compose-negative", "--compose-row-cap", "3000000", run_e2e.daytime.FLAG])
        self.assertEqual(code, 0)
        self.assertEqual(called.call_args.args[2]["compose"], "negative")
        self.assertEqual(called.call_args.args[2]["compose_row_cap"], 3_000_000)
        with mock.patch("co.e2e.run_e2e.run", return_value=0) as called_off:
            self.assertEqual(run_e2e.main(["--cases", "health", run_e2e.daytime.FLAG]), 0)
        self.assertNotIn("compose", called_off.call_args.args[2])
        ctx = SimpleNamespace(dry_run=False, case_names="", jobs=1, force_deploy=False, compose_mode="", compose_row_cap=None)
        engine.apply_opts(ctx, {"cases": "a", "jobs": 4, "force_deploy": True, "compose": "negative", "compose_row_cap": 500})
        self.assertEqual((ctx.case_names, ctx.jobs, ctx.force_deploy, ctx.compose_mode, ctx.compose_row_cap), ("a", 1, True, "negative", 500))


if __name__ == "__main__":
    unittest.main()
