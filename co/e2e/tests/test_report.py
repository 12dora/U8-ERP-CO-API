"""报告构建标识：deploy/prep 写入上下文、report.assemble 只读 state，以及 multi_report.merge 一致性判定。"""

from __future__ import annotations

import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from co.e2e import bridge_job, engine, flow, release, report
from co.e2e import multi_report as mr
from co.e2e.context import Run
from co.e2e.tests import support

_WAVE0 = ["health", "bad-signature", "account-foreign", "login"]
_CATALOG = tuple(_WAVE0 + ["dispatch-verify", "arrival-verify"])
_HASH_X = "1" * 64
_HASH_Y = "2" * 64


def _lane_report(cases: list[str], sha: str, src_hash: str) -> dict:
    return {
        "overall": "PASS",
        "rollback_verified": True,
        "git_sha": sha,
        "bridge_source_hash": src_hash,
        "tests": [{"name": name, "status": "PASS", "detail": "", "case": name, "duration_ms": 5} for name in cases],
    }


class ReportBuildIdentityTests(unittest.TestCase):
    def setUp(self) -> None:
        support.install()

    def tearDown(self) -> None:
        support.reset()

    def test_assemble_takes_identity_only_from_state_and_empty_when_absent(self) -> None:
        with mock.patch.object(report, "git_sha", side_effect=AssertionError("assemble 不应现算 git_sha")):
            provided = report.assemble(
                {
                    "reference": {},
                    "after": {},
                    "snapshots_made": True,
                    "reverted": True,
                    "git_sha": "abc1234",
                    "bridge_source_hash": _HASH_X,
                }
            )
            absent = report.assemble({"reference": {}, "after": {}, "snapshots_made": True, "reverted": True})
        self.assertEqual(provided["git_sha"], "abc1234")
        self.assertEqual(provided["bridge_source_hash"], _HASH_X)
        self.assertEqual(absent["git_sha"], "")
        self.assertEqual(absent["bridge_source_hash"], "")

    def test_deploy_records_hash_at_deploy_time_not_report_time(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            # 1) 实际部署路径：部署时 local_hash=X，之后改成 Y → 报告仍记 X
            ctx = Run(False, Path(tmp), mock.MagicMock())
            ctx.git_sha = "sha111"
            current = [_HASH_X]
            with (
                mock.patch.object(bridge_job, "local_hash", side_effect=lambda: current[0]),
                mock.patch.object(bridge_job, "can_skip", return_value=False),
                mock.patch.object(bridge_job, "upload_bridge", side_effect=lambda c, b: b),
                mock.patch.object(bridge_job, "build_kit"),
                mock.patch.object(bridge_job, "redeploy"),
                mock.patch.object(bridge_job, "load_service_secret"),
                mock.patch.object(bridge_job, "wait_until_healthy"),
            ):
                bridge_job.deploy_service(ctx)
            current[0] = _HASH_Y
            with mock.patch.object(bridge_job, "local_hash", return_value=_HASH_Y):
                doc = report.assemble(flow._report_state(ctx))
            self.assertEqual(doc["git_sha"], "sha111")
            self.assertEqual(doc["bridge_source_hash"], _HASH_X)

            # 2) 跳过部署路径：记验证过的 local
            ctx_skip = Run(False, Path(tmp), mock.MagicMock())
            with (
                mock.patch.object(bridge_job, "local_hash", return_value=_HASH_X),
                mock.patch.object(bridge_job, "can_skip", return_value=True),
                mock.patch.object(bridge_job, "load_service_secret"),
                mock.patch.object(bridge_job, "wait_until_healthy"),
            ):
                self.assertTrue(bridge_job.deploy_service(ctx_skip))
            doc_skip = report.assemble(flow._report_state(ctx_skip))
            self.assertEqual(doc_skip["bridge_source_hash"], _HASH_X)

            # 3) 打包期间文件变化（upload_bridge 返回 ""）→ 报告 bridge_source_hash 为 ""，门禁拒绝
            ctx_race = Run(False, Path(tmp), mock.MagicMock())
            with (
                mock.patch.object(bridge_job, "local_hash", return_value=_HASH_X),
                mock.patch.object(bridge_job, "can_skip", return_value=False),
                mock.patch.object(bridge_job, "upload_bridge", return_value=""),
                mock.patch.object(bridge_job, "build_kit"),
                mock.patch.object(bridge_job, "redeploy"),
                mock.patch.object(bridge_job, "load_service_secret"),
                mock.patch.object(bridge_job, "wait_until_healthy"),
            ):
                bridge_job.deploy_service(ctx_race)
            doc_race = report.assemble(flow._report_state(ctx_race))
            self.assertEqual(doc_race["bridge_source_hash"], "")
            merged_race = mr.merge(
                [mr.LaneResult("main", "801", 0, _lane_report(_CATALOG, "sha111", doc_race["bridge_source_hash"]))],
                _CATALOG,
                False,
            )
            with self.assertRaises(RuntimeError) as caught:
                release.verify_gate(merged_race, _HASH_X, "sha111", False)
            self.assertIn("bridge_source_hash", str(caught.exception))

    def test_prep_records_git_sha_once_and_skips_on_dry_run(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            ctx = Run(False, Path(tmp), mock.MagicMock())
            with (
                mock.patch.object(engine, "prepare_tree"),
                mock.patch.object(engine, "git_sha", return_value="sha999") as sha_fn,
                mock.patch.object(engine, "do_preflight", side_effect=RuntimeError("stop")),
            ):
                with self.assertRaises(RuntimeError):
                    engine._prep(ctx)
            self.assertEqual(ctx.git_sha, "sha999")
            self.assertEqual(ctx.bridge_source_hash, "")
            self.assertEqual(sha_fn.call_count, 1)

            dry = Run(True, Path(tmp), mock.MagicMock())
            with (
                mock.patch.object(engine, "prepare_tree"),
                mock.patch.object(engine, "git_sha", side_effect=AssertionError("dry-run 不记 git_sha")),
                mock.patch.object(engine, "do_preflight"),
                mock.patch.object(engine, "do_fingerprint"),
            ):
                engine._prep(dry)
            self.assertEqual(dry.git_sha, "")
            self.assertEqual(dry.bridge_source_hash, "")

    def test_git_sha_returns_empty_on_failure(self) -> None:
        with mock.patch.object(report.subprocess, "run", side_effect=OSError("no git")):
            self.assertEqual(report.git_sha(), "")
        failed = subprocess.CompletedProcess(["git"], 128, b"", b"not a git repo")
        with mock.patch.object(report.subprocess, "run", return_value=failed):
            self.assertEqual(report.git_sha(), "")

    def test_multi_merge_copies_build_identity_when_lanes_agree(self) -> None:
        lanes = [
            mr.LaneResult("main", "801", 0, _lane_report(_WAVE0 + ["arrival-verify"], "sha111", "hash111")),
            mr.LaneResult("lane2", "802", 0, _lane_report(_WAVE0 + ["dispatch-verify"], "sha111", "hash111")),
        ]
        merged = mr.merge(lanes, _CATALOG, False)
        self.assertEqual(merged["overall"], "PASS", merged["reasons"])
        self.assertEqual(merged["git_sha"], "sha111")
        self.assertEqual(merged["bridge_source_hash"], "hash111")

    def test_multi_merge_fails_when_git_sha_or_source_hash_differs(self) -> None:
        diff_sha = [
            mr.LaneResult("main", "801", 0, _lane_report(_WAVE0 + ["arrival-verify"], "sha111", "hash111")),
            mr.LaneResult("lane2", "802", 0, _lane_report(_WAVE0 + ["dispatch-verify"], "sha222", "hash111")),
        ]
        merged = mr.merge(diff_sha, _CATALOG, False)
        self.assertEqual(merged["overall"], "FAIL")
        self.assertIn("各通道的构建不一致", merged["reasons"])
        self.assertEqual(merged["git_sha"], "")
        self.assertEqual(merged["bridge_source_hash"], "hash111")

        diff_hash = [
            mr.LaneResult("main", "801", 0, _lane_report(_WAVE0 + ["arrival-verify"], "sha111", "hash111")),
            mr.LaneResult("lane2", "802", 0, _lane_report(_WAVE0 + ["dispatch-verify"], "sha111", "hash222")),
        ]
        merged_h = mr.merge(diff_hash, _CATALOG, False)
        self.assertEqual(merged_h["overall"], "FAIL")
        self.assertIn("各通道的构建不一致", merged_h["reasons"])
        self.assertEqual(merged_h["git_sha"], "sha111")
        self.assertEqual(merged_h["bridge_source_hash"], "")


if __name__ == "__main__":
    unittest.main()
