"""正式桥发布 co/e2e/release.py：门禁校验、试运行、空闲核对、锁与失败处理。不连接服务器。"""

from __future__ import annotations

import contextlib
import io
import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from co.e2e import bridge_job, insession, kitpack, lanelock, multi_report, protect, release, settings
from co.e2e.context import Run
from co.e2e.remote import RemoteResult
from co.e2e.tests import support

_HASH = "a" * 64
_SHA = "1234567890abcdef1234567890abcdef12345678"
_OTHER_SHA = "fedcba0987654321fedcba0987654321fedcba09"


def _gate(**changes: object) -> dict:
    doc: dict = {
        "kind": "multi",
        "dry_run": False,
        "overall": "PASS",
        "git_sha": _SHA,
        "bridge_source_hash": _HASH,
        "lanes": [
            {"lane": "main", "account": "801", "overall": "PASS", "rollback_verified": True},
            {"lane": "lane2", "account": "802", "overall": "PASS", "rollback_verified": True},
        ],
    }
    doc.update(changes)
    return doc


def _prod_dict(report_dir: Path, business_hours: dict | None = None) -> dict:
    data = support.sample_dict()
    data["bridge"]["service_name"] = "u8co-prod"
    data["bridge"]["root"] = r"C:\ProgramData\U8Co\u8co-prod"
    data["bridge"]["port"] = 18089
    data["bridge"]["url"] = "http://192.0.2.10:18089/u8co"
    data["report"]["dir"] = str(report_dir)
    if business_hours is not None:
        data["business_hours"] = business_hours
    return data


class _FakeRemote:
    def __init__(self, idle_code: int = 0, idle_out: str = "") -> None:
        self.calls: list[str] = []
        self.idle_code = idle_code
        self.idle_out = idle_out

    def assert_idle(self) -> RemoteResult:
        self.calls.append("assert_idle")
        return RemoteResult(self.idle_code, self.idle_out)

    def ensure_dirs(self) -> RemoteResult:
        self.calls.append("ensure_dirs")
        return RemoteResult(0, "ok")

    def upload_many(self, paths: list[Path], remote_dir_win: str) -> None:
        del paths, remote_dir_win
        self.calls.append("upload_many")

    def upload(self, local: Path, remote_win: str) -> None:
        del local, remote_win
        self.calls.append("upload")

    def run_script(self, name: str, named: dict | None, timeout: int) -> RemoteResult:
        del named, timeout
        self.calls.append(name)
        return RemoteResult(0, name + " ok")

    def run_fixed(self, command: str, timeout: int) -> RemoteResult:
        del timeout
        self.calls.append(command)
        return RemoteResult(0, command + " ok")


class VerifyGateTests(unittest.TestCase):
    def test_valid_gate_passes(self) -> None:
        check = release.verify_gate(_gate(), _HASH, _SHA, dirty=False)
        self.assertEqual(check.lanes, 2)
        self.assertEqual(check.git_sha, _SHA)
        self.assertEqual(check.source_hash, _HASH)
        self.assertEqual(check.note, "")

    def test_refuses_not_merged(self) -> None:
        doc = _gate()
        doc.pop("kind")
        with self.assertRaises(RuntimeError) as caught:
            release.verify_gate(doc, _HASH, _SHA, False)
        self.assertIn("多通道合并报告", str(caught.exception))

    def test_refuses_non_pass(self) -> None:
        for verdict in ("FAIL", "DRY-RUN", ""):
            with self.subTest(verdict=verdict), self.assertRaises(RuntimeError):
                release.verify_gate(_gate(overall=verdict), _HASH, _SHA, False)

    def test_refuses_rollback_false(self) -> None:
        lanes = [
            {"lane": "main", "overall": "PASS", "rollback_verified": True},
            {"lane": "lane2", "overall": "PASS", "rollback_verified": False},
        ]
        with self.assertRaises(RuntimeError) as caught:
            release.verify_gate(_gate(lanes=lanes), _HASH, _SHA, False)
        self.assertIn("rollback_verified", str(caught.exception))

    def test_refuses_in_session_merged_report_via_verdict(self) -> None:
        # multi_report.merge 会把含 in-session 通道的合并报告判为 FAIL，release 凭结论直接拒绝。
        raw = {
            "overall": "PASS",
            "git_sha": _SHA,
            "bridge_source_hash": _HASH,
            "tests": [{"name": "health", "status": "PASS", "detail": "", "case": "health", "duration_ms": 1}],
        }
        raw.update(insession.in_session_fields(raw))
        merged = multi_report.merge([multi_report.LaneResult("main", "801", 0, raw)], ("health",), False)
        self.assertEqual(merged["overall"], "FAIL")
        with self.assertRaises(RuntimeError) as caught:
            release.verify_gate(merged, _HASH, _SHA, False)
        self.assertIn("不是 PASS", str(caught.exception))

    def test_refuses_hash_missing_or_mismatch(self) -> None:
        with self.assertRaises(RuntimeError):
            release.verify_gate(_gate(bridge_source_hash=""), _HASH, _SHA, False)
        with self.assertRaises(RuntimeError):
            release.verify_gate(_gate(), "b" * 64, _SHA, False)

    def test_sha_differs_dirty_refuses_clean_allows_with_note(self) -> None:
        with self.assertRaises(RuntimeError) as caught:
            release.verify_gate(_gate(), _HASH, _OTHER_SHA, dirty=True)
        self.assertIn("未提交改动", str(caught.exception))

        check = release.verify_gate(_gate(), _HASH, _OTHER_SHA, dirty=False)
        self.assertIn("允许继续", check.note)

    def test_resumed_gate_noted_and_rollback_still_required(self) -> None:
        doc = _gate(resumed_from="multi-20261001-010000-00-abcdef")
        doc["lanes"].append({"lane": "main", "overall": "REUSED", "rollback_verified": True, "reused_from": "multi-20261001-010000-00-abcdef"})
        self.assertIn("multi-20261001-010000-00-abcdef", release.verify_gate(doc, _HASH, _SHA, False).note)
        both = release.verify_gate(doc, _HASH, _OTHER_SHA, False).note
        self.assertIn("续跑", both)
        self.assertIn("允许继续", both)
        doc["lanes"][-1]["rollback_verified"] = False
        with self.assertRaises(RuntimeError):
            release.verify_gate(doc, _HASH, _SHA, False)

    def test_kit_dirty_uses_kitpack_roots_single_owner(self) -> None:
        self.assertFalse(hasattr(release, "KIT_PATHS"))
        done = subprocess.CompletedProcess(["git"], 0, b" M co/bridge/src/Program.cs\0", b"")
        with mock.patch.object(release.subprocess, "run", return_value=done) as run:
            self.assertTrue(release.kit_dirty())
        argv = run.call_args.args[0]
        self.assertEqual(tuple(argv[argv.index("--") + 1 :]), kitpack.KIT_ROOTS)

    def test_kit_files_all_under_kit_roots(self) -> None:
        def assert_all_under(base: Path) -> None:
            roots = [(base / rel).resolve() for rel in kitpack.KIT_ROOTS]
            items = kitpack.kit_files(base)
            self.assertTrue(items)
            for path, _name in items:
                full = path.resolve()
                self.assertTrue(
                    any(full == entry or entry in full.parents for entry in roots),
                    f"{full} 不在 KIT_ROOTS 之下",
                )

        assert_all_under(kitpack.repo_root())
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for rel, body in (
                ("co/bridge/src/Program.cs", "class P {}"),
                ("co/bridge/sql/ia/post.sql", "SELECT 1;"),
                ("co/bridge/res/compat-refs.txt", "ok"),
                ("co/bridge/build.ps1", "# build"),
                ("co/bridge/u8co-bridge.exe.config", "<configuration/>"),
                ("co/SafePath.ps1", "# safe"),
                ("co/Version.ps1", "# version"),
                ("VERSION", "0.2.0"),
            ):
                target = root / rel
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_text(body, encoding="utf-8")
            assert_all_under(root)


class ReleaseFlowTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.gate_path = self.root / "gate.json"
        self.gate_path.write_text(json.dumps(_gate(), ensure_ascii=False), encoding="utf-8")
        self.cfg_path = self.root / "release.json"
        self.cfg_path.write_text(
            json.dumps(_prod_dict(self.root / "reports"), ensure_ascii=False),
            encoding="utf-8",
        )
        # 部署脚本与门禁提交的核对另有用例（CheckScriptsTests），这里视为一致。
        scripts = mock.patch.object(release, "check_scripts")
        scripts.start()
        self.addCleanup(scripts.stop)

    def tearDown(self) -> None:
        settings.use(None)
        self.tmp.cleanup()

    def test_dry_run_touches_nothing_remote(self) -> None:
        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "deploy_release", side_effect=AssertionError("dry-run 不应部署")),
            contextlib.redirect_stdout(out),
        ):
            code = release.main(["--gate", str(self.gate_path), "--dry-run"])
        text = out.getvalue()
        self.assertEqual(code, 0, text)
        self.assertIn("门禁报告 PASS（2 条通道，git 1234567）", text)
        self.assertIn("试运行（未接触远端）", text)
        self.assertIn("u8co-prod", text)
        self.assertFalse((self.root / "reports").exists())

    def test_run_release_refuses_when_sha_differs_and_kit_dirty(self) -> None:
        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_OTHER_SHA),
            mock.patch.object(release, "kit_dirty", return_value=True),
            mock.patch.object(release, "deploy_release", side_effect=AssertionError("不应部署")),
            contextlib.redirect_stdout(out),
        ):
            code = release.main(["--gate", str(self.gate_path)])
        self.assertEqual(code, 1)
        self.assertIn("未提交改动", out.getvalue())

    def test_happy_path_checks_idle_holds_signals_and_deploys_in_scope(self) -> None:
        remote = _FakeRemote()
        events: list[str] = []

        def fake_hold(ctx):
            del ctx
            events.append("hold")
            return {"token": 1}

        def fake_release_sig(prev):
            events.append(f"release:{prev['token']}")

        def fake_deploy(ctx, expect_hash: str = "") -> bool:
            protect.assert_unprotected(settings.conf())
            self.assertEqual(expect_hash, _HASH)
            events.append("deploy:" + settings.conf().service_name)
            self.assertTrue(ctx.report_dir.is_dir())
            return False

        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "hold_signals", side_effect=fake_hold),
            mock.patch.object(release, "release_signals", side_effect=fake_release_sig),
            mock.patch.object(release, "deploy_service", side_effect=fake_deploy),
            contextlib.redirect_stdout(out),
        ):
            code = release.run_release(self.gate_path, self.cfg_path, dry_run=False, remote=remote)  # type: ignore[arg-type]
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.load_lane(self.cfg_path))
        text = out.getvalue()
        self.assertEqual(code, 0, text)
        self.assertEqual(events, ["hold", "deploy:u8co-prod", "release:1"])
        self.assertEqual(remote.calls, ["assert_idle", "ensure_dirs", "upload_many"])
        self.assertIn("release ok", text)
        self.assertNotIn("跳过部署", text)

    def test_refuses_when_remote_not_idle_before_uploading(self) -> None:
        remote = _FakeRemote(idle_code=1, idle_out="服务器上已有会话标记，不覆盖脚本和配置\n第二行")
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "deploy_service", side_effect=AssertionError("不空闲不应部署")),
        ):
            with self.assertRaises(RuntimeError) as caught:
                release.run_release(self.gate_path, self.cfg_path, dry_run=False, remote=remote)  # type: ignore[arg-type]
        self.assertNotIsInstance(caught.exception, release.ReleaseFailed)
        msg = str(caught.exception)
        self.assertEqual(len(msg.splitlines()), 1)
        self.assertIn("远端不空闲", msg)
        self.assertIn("服务器上已有会话标记", msg)
        self.assertEqual(remote.calls, ["assert_idle"])

    def test_deploy_failure_prints_log_dir_warning_and_scrubs_secret(self) -> None:
        remote = _FakeRemote()
        secret = "top-secret-hex-9999"

        def fail_deploy(ctx, expect_hash: str = "") -> bool:
            del expect_hash
            ctx.needles.append(secret)
            raise RuntimeError("redeploy boom with " + secret)

        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "make_remote", return_value=remote),
            mock.patch.object(release, "deploy_service", side_effect=fail_deploy),
            contextlib.redirect_stdout(out),
        ):
            code = release.main(["--gate", str(self.gate_path)])
        text = out.getvalue()
        self.assertEqual(code, 1)
        self.assertNotIn(secret, text)
        self.assertIn("日志目录：", text)
        self.assertIn("请立即检查正式桥服务状态", text)

    def test_overlapping_release_blocked_by_exclusive_lane_lock(self) -> None:
        cfg = settings.load_lane(self.cfg_path)
        remote = _FakeRemote()
        settings.use(cfg)
        try:
            with lanelock.session_lock(True):
                with self.assertRaises(RuntimeError) as caught:
                    release.deploy_release(cfg, _HASH, remote=remote)  # type: ignore[arg-type]
        finally:
            settings.use(None)
        self.assertIn("通道", str(caught.exception))
        self.assertEqual(remote.calls, [])

    def test_release_ignores_business_hours(self) -> None:
        bh = {"days": "1-7", "start": "00:00", "end": "23:59"}
        bh_cfg = self.root / "release-bh.json"
        bh_cfg.write_text(json.dumps(_prod_dict(self.root / "reports-bh", bh), ensure_ascii=False), encoding="utf-8")
        remote = _FakeRemote()
        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(bh_cfg)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "deploy_service", return_value=True),
            contextlib.redirect_stdout(out),
        ):
            code = release.run_release(self.gate_path, bh_cfg, dry_run=False, remote=remote)  # type: ignore[arg-type]
        self.assertEqual(code, 0)
        self.assertIn("release ok（正式桥已是该构建，跳过部署）", out.getvalue())

    def test_main_returns_1_on_refusal(self) -> None:
        bad_gate = self.root / "fail.json"
        bad_gate.write_text(json.dumps(_gate(overall="FAIL")), encoding="utf-8")
        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            contextlib.redirect_stdout(out),
        ):
            code = release.main(["--gate", str(bad_gate)])
        self.assertEqual(code, 1)
        self.assertIn("不是 PASS", out.getvalue())

    def test_hash_change_between_verify_and_deploy_refuses_without_upload(self) -> None:
        remote = _FakeRemote()
        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", side_effect=[_HASH, "b" * 64]),
            mock.patch.object(bridge_job, "pack_bridge", side_effect=AssertionError("不应打包")),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "make_remote", return_value=remote),
            contextlib.redirect_stdout(out),
        ):
            code = release.main(["--gate", str(self.gate_path)])
        text = out.getvalue()
        self.assertEqual(code, 1)
        self.assertIn("工作区的桥源码与门禁报告不一致，拒绝部署", text)
        self.assertNotIn("请立即检查正式桥服务状态", text)
        self.assertEqual(remote.calls, [])
        self.assertNotIn("bridge-hash.ps1", remote.calls)
        self.assertNotIn("service-redeploy.ps1", remote.calls)

    def test_deploy_service_refuses_before_redeploy_if_packed_hash_differs(self) -> None:
        support.install()
        try:
            remote = _FakeRemote()
            ctx = Run(False, self.root, remote)  # type: ignore[arg-type]
            with (
                mock.patch.object(bridge_job, "local_hash", side_effect=[_HASH, "b" * 64]),
                mock.patch.object(bridge_job, "can_skip", return_value=False),
                mock.patch.object(bridge_job, "pack_bridge"),
                self.assertRaises(RuntimeError) as caught,
            ):
                bridge_job.deploy_service(ctx, expect_hash=_HASH)
            self.assertEqual(str(caught.exception), "工作区的桥源码与门禁报告不一致，拒绝部署")
            self.assertNotIn("build", remote.calls)
            self.assertNotIn("service-redeploy.ps1", remote.calls)
        finally:
            support.reset()

    def test_deploy_in_scope_catches_unexpected_exception_and_passes_keyboard_interrupt(self) -> None:
        remote = _FakeRemote()
        out = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "make_remote", return_value=remote),
            mock.patch.object(release, "deploy_service", side_effect=ValueError("unexpected")),
            contextlib.redirect_stdout(out),
        ):
            code = release.main(["--gate", str(self.gate_path)])
        self.assertEqual(code, 1)
        self.assertIn("日志目录：", out.getvalue())
        self.assertIn("请立即检查正式桥服务状态", out.getvalue())

        out_int = io.StringIO()
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.cfg_path)}),
            mock.patch.object(release, "local_hash", return_value=_HASH),
            mock.patch.object(release, "git_sha", return_value=_SHA),
            mock.patch.object(release, "make_remote", return_value=remote),
            mock.patch.object(remote, "ensure_dirs", side_effect=KeyboardInterrupt),
            contextlib.redirect_stdout(out_int),
        ):
            code2 = release.main(["--gate", str(self.gate_path)])
        self.assertEqual(code2, 1)
        self.assertIn("收到中断", out_int.getvalue())
        self.assertNotIn("请立即检查正式桥服务状态", out_int.getvalue())



class CheckScriptsTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        root = Path(self.tmp.name)
        scripts = root / "co" / "e2e" / "remote"
        scripts.mkdir(parents=True)
        (scripts / "service-redeploy.ps1").write_text("# v1\n", encoding="utf-8")
        env = {**os.environ, "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@example.com",
               "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@example.com"}
        self.git = lambda *a: subprocess.run(["git", "-C", str(root), *a], check=True, capture_output=True, env=env)
        self.git("init", "-q")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "v1")
        self.first = self.git("rev-parse", "HEAD").stdout.decode().strip()
        self.root, self.scripts = root, scripts
        for name, value in (("repo_root", root), ("SCRIPTS_DIR", scripts)):
            patcher = mock.patch.object(release, name, value if name == "SCRIPTS_DIR" else (lambda: value))
            patcher.start()
            self.addCleanup(patcher.stop)

    def test_clean_and_same_as_gate_passes(self) -> None:
        release.check_scripts(self.first)

    def test_uncommitted_change_refuses(self) -> None:
        (self.scripts / "service-redeploy.ps1").write_text("# v2\n", encoding="utf-8")
        with self.assertRaises(RuntimeError) as caught:
            release.check_scripts(self.first)
        self.assertIn("未提交改动", str(caught.exception))

    def test_changed_since_gate_commit_refuses(self) -> None:
        (self.scripts / "service-redeploy.ps1").write_text("# v2\n", encoding="utf-8")
        self.git("commit", "-q", "-am", "v2")
        with self.assertRaises(RuntimeError) as caught:
            release.check_scripts(self.first)
        self.assertIn("与门禁提交不一致", str(caught.exception))

    def test_missing_gate_sha_refuses(self) -> None:
        with self.assertRaises(RuntimeError):
            release.check_scripts("")


if __name__ == "__main__":
    unittest.main()
