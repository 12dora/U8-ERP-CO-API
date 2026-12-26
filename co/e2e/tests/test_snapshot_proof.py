"""还原基准只取快照时点指纹，和挑单、部署同时做；失败时照样停服务、还原、判为未核实。不连接服务器。"""

from __future__ import annotations

import contextlib
import io
import json
import signal
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

from co.e2e import engine, settings
from co.e2e.remote import RemoteResult
from co.e2e.tests import support


class RunRemote:
    def __init__(self) -> None:
        self.events: list[str] = []
        # 快照指纹在部署开始之后才返回：指纹和部署不同时做就超时。
        self.deploying = threading.Event()
        self.hold_snapshot = True
        self.snapshot_code = 0

    def run_script(self, name: str, named: dict | None, timeout: int) -> RemoteResult:
        del timeout
        if name == "fingerprint.ps1":
            return self._fingerprint(str((named or {})["Source"]))
        self.events.append(name)
        out = name
        if name == "session-status.ps1" and named and named.get("Tag"):
            out += "\ntag " + named["Tag"]
        return RemoteResult(0, out)

    def _fingerprint(self, source: str) -> RemoteResult:
        code = 0
        if source == "snapshot":
            if self.hold_snapshot and not self.deploying.wait(5):
                code = 1
            code = code or self.snapshot_code
        self.events.append("fingerprint-" + source)
        return RemoteResult(code, "fingerprint")

    def download(self, remote_win: str, local: Path) -> None:
        doc: dict = {}
        if remote_win.endswith("session-status.json"):
            doc = {"config": support.status_identity()}
        for database in settings.conf().databases:
            if remote_win.rsplit("\\", 1)[-1] in ("fp-" + database + ".json", "fp-inrevert-" + database + ".json"):
                row = {"schema": "dbo", "name": "T", "rows": 1, "checksum": 1, "error": ""}
                doc = {"database": database, "tables": [row]}
        local.write_text(json.dumps(doc), encoding="utf-8")

    def upload(self, local: Path, remote_win: str) -> None:
        del local, remote_win

    def ensure_dirs(self) -> RemoteResult:
        self.events.append("ensure-dirs")
        return RemoteResult(0, "ok")


class SnapshotProofTests(unittest.TestCase):
    def setUp(self) -> None:
        self.folder = tempfile.TemporaryDirectory()
        support.install(support.make_config(report__dir=self.folder.name))
        self.remote = RunRemote()
        self.deploy_error = ""
        self.sigterm = signal.getsignal(signal.SIGTERM)
        for target, extra in (
            ("co.e2e.flow.make_remote", {"return_value": self.remote}),
            ("co.e2e.engine.prepare_tree", {}),
            ("co.e2e.engine.do_preflight", {}),
            ("co.e2e.engine._cred_ready", {}),
            ("co.e2e.engine.do_pick", {}),
            ("co.e2e.engine.capture_msgcenter", {}),
            ("co.e2e.flow.capture_msgcenter", {}),
            ("co.e2e.session_ops.write_both_markers", {}),
            ("co.e2e.engine.git_sha", {"return_value": ""}),
            ("co.e2e.engine.deploy_service", {"side_effect": self._deploy}),
        ):
            self._patch(target, **extra)
        self.suite = self._patch("co.e2e.engine.run_suite", side_effect=self._suite)

    def _patch(self, target: str, **extra: object) -> mock.MagicMock:
        patcher = mock.patch(target, **extra)
        self.addCleanup(patcher.stop)
        return patcher.start()

    def tearDown(self) -> None:
        signal.signal(signal.SIGTERM, self.sigterm)
        support.reset()
        self.folder.cleanup()

    def _deploy(self, ctx) -> bool:
        self.remote.deploying.set()
        if self.deploy_error:
            raise RuntimeError(self.deploy_error)
        return True

    def _suite(self, ctx, *args: object) -> None:
        del args
        self.remote.events.append("cases" if ctx.reference is not None else "cases-without-reference")
        ctx.add_test("health", "PASS", "ok")

    def go(self, dry_run: bool = False) -> tuple[int, dict, Path]:
        with contextlib.redirect_stdout(io.StringIO()):
            code = engine.run(dry_run)
        folder = next(Path(self.folder.name).glob("*/report.json")).parent
        return code, json.loads((folder / "report.json").read_text(encoding="utf-8")), folder

    def test_snapshot_fingerprint_overlaps_deploy_and_no_live_one_before(self) -> None:
        code, report, folder = self.go()
        events = self.remote.events
        self.assertEqual(code, 0, report["reasons"])
        self.assertTrue(report["rollback_verified"])
        self.assertFalse((folder / "fingerprint-before.json").exists())
        self.assertLess(events.index("snapshot-create.ps1"), events.index("fingerprint-snapshot"))
        self.assertLess(events.index("fingerprint-snapshot"), events.index("cases"))
        # 在线库指纹只剩还原之后那一份。
        self.assertGreater(events.index("fingerprint-live"), events.index("snapshot-revert.ps1"))

    def test_fingerprint_failure_restores_and_is_not_verified(self) -> None:
        self.remote.snapshot_code = 1
        code, report, _ = self.go()
        events = self.remote.events
        self.assertEqual(code, 1)
        self.assertEqual(report["overall"], "FAIL")
        self.assertFalse(report["rollback_verified"])
        self.assertIn("没有快照指纹，不能证明已经还原", report["fingerprint_diff"])
        self.assertTrue(any("fingerprint-snapshot-" in line for line in report["reasons"]))
        self.suite.assert_not_called()
        self.assertLess(events.index("service-stop.ps1"), events.index("snapshot-revert.ps1"))
        self.assertIn("watchdog-disarm.ps1", events)
        self.assertIn("service-start.ps1", events)

    def test_deploy_failure_waits_for_fingerprint_before_restore(self) -> None:
        self.deploy_error = "build 失败"
        code, report, _ = self.go()
        events = self.remote.events
        self.assertEqual(code, 1)
        self.assertTrue(any("build 失败" in line for line in report["reasons"]))
        self.suite.assert_not_called()
        self.assertLess(events.index("fingerprint-snapshot"), events.index("service-stop.ps1"))
        self.assertTrue(report["rollback_verified"])

    def test_dry_run_takes_live_fingerprint_only(self) -> None:
        code, _, folder = self.go(dry_run=True)
        self.assertEqual(code, 0)
        self.assertEqual(set(self.remote.events), {"fingerprint-live"})
        self.assertTrue((folder / "fingerprint-before.json").is_file())


if __name__ == "__main__":
    unittest.main()
