"""通道池 co/e2e/pool.py：本机状态查询、顺序选空闲通道、锁行为与失败策略。不连接服务器。"""

from __future__ import annotations

import contextlib
import fcntl
import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from co.e2e import kitpack, lanelock, markers, pool, protect, session_ops, settings
from co.e2e.tests import support


def _write_lane(root: Path, code: str, port: int) -> tuple[Path, Path]:
    data = support.lane_dict(code)
    data["account"]["denied"] = ["001", "002", "003"]
    report_dir = root / f"reports-{code}"
    report_dir.mkdir(parents=True, exist_ok=True)
    data["report"] = {"dir": str(report_dir)}
    data["bridge"]["port"] = port
    data["bridge"]["url"] = f"http://192.0.2.10:{port}/u8co"
    cfg_path = root / f"{code}.json"
    cfg_path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    return cfg_path, report_dir


def _hold_lock(path: Path, exclusive: bool = True) -> int:
    fd = os.open(path, os.O_RDWR | os.O_CREAT, 0o600)
    fcntl.flock(fd, (fcntl.LOCK_EX if exclusive else fcntl.LOCK_SH) | fcntl.LOCK_NB)
    return fd


class PoolTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.l1, self.r1 = _write_lane(self.root, "801", 18091)
        self.l2, self.r2 = _write_lane(self.root, "802", 18092)
        self.l3, self.r3 = _write_lane(self.root, "803", 18093)
        self.pool_file = self.root / "pool.json"
        self.pool_file.write_text(
            json.dumps({"classes": {"main": [str(self.l1), str(self.l2), str(self.l3)]}}),
            encoding="utf-8",
        )
        self.env = {
            pool.ENV_POOL: str(self.pool_file),
            protect.ENV_RELEASE_CONFIG: protect.DISABLED_SENTINEL,
        }

    def tearDown(self) -> None:
        self.tmp.cleanup()

    def test_uses_single_owner_accessors_from_lanelock_and_markers(self) -> None:
        self.assertFalse(hasattr(pool, "SESSION_LOCK"))
        self.assertFalse(hasattr(pool, "SESSION_MARKER"))

    def test_list_reports_idle_session_and_busy_states(self) -> None:
        markers.linux_marker_path_in(self.r2).write_text("{}", encoding="utf-8")
        fd = _hold_lock(lanelock.lock_path_in(self.r3), exclusive=True)
        out = io.StringIO()
        try:
            with mock.patch.dict(os.environ, self.env), contextlib.redirect_stdout(out):
                code = pool.main(["list"])
        finally:
            os.close(fd)
        self.assertEqual(code, 0)
        lines = out.getvalue().splitlines()
        self.assertEqual(lines[0], "[main]")
        self.assertIn("801  idle", lines[1])
        self.assertIn("802  session", lines[2])
        self.assertIn("803  busy", lines[3])

    def test_shared_lock_probe_does_not_block_concurrent_shared_commands(self) -> None:
        lock_file = lanelock.lock_path_in(self.r1)
        fd = _hold_lock(lock_file, exclusive=False)
        try:
            self.assertFalse(pool._is_locked(lock_file))
            markers.linux_marker_path_in(self.r1).write_text("{}", encoding="utf-8")
            self.assertEqual(pool.lane_state(settings.load_lane(self.l1)), "session")
        finally:
            os.close(fd)

    def test_list_detects_pool_lock_as_busy(self) -> None:
        fd = _hold_lock(self.r1 / pool.POOL_LOCK)
        try:
            self.assertEqual(pool.lane_state(settings.load_lane(self.l1)), "busy")
        finally:
            os.close(fd)
        self.assertEqual(pool.lane_state(settings.load_lane(self.l1)), "idle")

    def test_open_picks_first_idle_skips_marker_and_locked_and_prints_exact_export(self) -> None:
        markers.linux_marker_path_in(self.r1).write_text("{}", encoding="utf-8")
        fd = _hold_lock(lanelock.lock_path_in(self.r2))
        seen: list[tuple[list[str], str, bool]] = []

        def fake_run_open(cmd: list[str], env: dict[str, str]) -> int:
            locked = pool._is_locked(self.r3 / pool.POOL_LOCK)
            seen.append((cmd, env[settings.ENV_PATH], locked))
            return 0

        out, err = io.StringIO(), io.StringIO()
        try:
            with (
                mock.patch.dict(os.environ, self.env),
                mock.patch.object(pool, "_run_open", side_effect=fake_run_open),
                contextlib.redirect_stdout(out),
                contextlib.redirect_stderr(err),
            ):
                code = pool.main(["open", "--class", "main", "--minutes", "60"])
        finally:
            os.close(fd)
        self.assertEqual(code, 0, err.getvalue())
        self.assertEqual(out.getvalue(), f"export {settings.ENV_PATH}={self.l3.resolve()}\n")
        self.assertEqual(len(seen), 1)
        self.assertIn("--watchdog-min", seen[0][0])
        self.assertIn("60", seen[0][0])
        self.assertEqual(seen[0][1], str(self.l3.resolve()))
        self.assertTrue(seen[0][2], "子进程运行期间应持有 pool.lock")
        self.assertFalse(pool._is_locked(self.r3 / pool.POOL_LOCK), "命令退出后应释放 pool.lock")

    def test_open_continues_only_on_refusal_exit_code(self) -> None:
        fd = _hold_lock(self.r1 / pool.POOL_LOCK)
        tried: list[str] = []

        def fake_run_open(cmd: list[str], env: dict[str, str]) -> int:
            del cmd
            path = env[settings.ENV_PATH]
            tried.append(path)
            return session_ops.EXIT_REFUSED if path == str(self.l2.resolve()) else 0

        out, err = io.StringIO(), io.StringIO()
        try:
            with (
                mock.patch.dict(os.environ, self.env),
                mock.patch.object(pool, "_run_open", side_effect=fake_run_open),
                contextlib.redirect_stdout(out),
                contextlib.redirect_stderr(err),
            ):
                code = pool.main(["open", "--class", "main"])
        finally:
            os.close(fd)
        self.assertEqual(code, 0)
        self.assertEqual(tried, [str(self.l2.resolve()), str(self.l3.resolve())])
        self.assertEqual(out.getvalue(), f"export {settings.ENV_PATH}={self.l3.resolve()}\n")

    def test_open_stops_with_exit_1_after_non_refusal_failure(self) -> None:
        tried: list[str] = []

        def fake_run_open(cmd: list[str], env: dict[str, str]) -> int:
            del cmd
            tried.append(env[settings.ENV_PATH])
            return 1

        out, err = io.StringIO(), io.StringIO()
        with (
            mock.patch.dict(os.environ, self.env),
            mock.patch.object(pool, "_run_open", side_effect=fake_run_open),
            contextlib.redirect_stdout(out),
            contextlib.redirect_stderr(err),
        ):
            code = pool.main(["open", "--class", "main"])
        self.assertEqual(code, 1)
        self.assertEqual(out.getvalue(), "")
        self.assertEqual(tried, [str(self.l1.resolve())], "非拒绝失败后不应继续尝试后续通道")
        err_text = err.getvalue()
        self.assertIn(f"{settings.ENV_PATH}={self.l1.resolve()} python -m co.e2e.session status", err_text)
        self.assertIn("退出码 1", err_text)
        self.assertNotIn("failed(", err_text)
        self.assertIn("801", err_text)

    def test_open_skips_lane_on_pool_lock_oserror(self) -> None:
        real_try = pool._try_pool_lock

        def flaky_lock(report_dir: Path):
            if report_dir == self.r1:
                raise PermissionError("read-only")
            return real_try(report_dir)

        out, err = io.StringIO(), io.StringIO()
        with (
            mock.patch.dict(os.environ, self.env),
            mock.patch.object(pool, "_try_pool_lock", side_effect=flaky_lock),
            mock.patch.object(pool, "_run_open", return_value=0),
            contextlib.redirect_stdout(out),
            contextlib.redirect_stderr(err),
        ):
            code = pool.main(["open", "--class", "main"])
        self.assertEqual(code, 0)
        self.assertEqual(out.getvalue(), f"export {settings.ENV_PATH}={self.l2.resolve()}\n")

    def test_run_open_redirects_child_stdout_to_stderr_and_uses_repo_root_cwd(self) -> None:
        script = "import os, sys; print('CHILD_OUT:' + os.getcwd()); print('CHILD_ERR', file=sys.stderr)"
        cmd = [sys.executable, "-c", script]
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = pool._run_open(cmd, dict(os.environ))
        self.assertEqual(code, 0)
        self.assertEqual(out.getvalue(), "")
        self.assertIn("CHILD_OUT:" + str(kitpack.repo_root()), err.getvalue())
        self.assertIn("CHILD_ERR", err.getvalue())

        # 同时覆盖 stderr 有 fileno 的直通路径。
        with tempfile.TemporaryFile(mode="w+", encoding="utf-8") as err_file:
            out2 = io.StringIO()
            with contextlib.redirect_stdout(out2), contextlib.redirect_stderr(err_file):
                code2 = pool._run_open(cmd, dict(os.environ))
            err_file.seek(0)
            captured = err_file.read()
        self.assertEqual(code2, 0)
        self.assertEqual(out2.getvalue(), "")
        self.assertIn("CHILD_OUT:" + str(kitpack.repo_root()), captured)

    def test_open_exit_3_when_no_lane_available(self) -> None:
        markers.linux_marker_path_in(self.r1).write_text("{}", encoding="utf-8")
        fd = _hold_lock(lanelock.lock_path_in(self.r2))
        out, err = io.StringIO(), io.StringIO()
        try:
            with (
                mock.patch.dict(os.environ, self.env),
                mock.patch.object(pool, "_run_open", return_value=session_ops.EXIT_REFUSED),
                contextlib.redirect_stdout(out),
                contextlib.redirect_stderr(err),
            ):
                code = pool.main(["open", "--class", "main"])
        finally:
            os.close(fd)
        self.assertEqual(code, 3)
        self.assertEqual(out.getvalue(), "")
        self.assertIn("类 main 没有空闲通道：", err.getvalue())
        self.assertIn("801: session", err.getvalue())
        self.assertIn("802: busy", err.getvalue())
        self.assertIn("803: refused", err.getvalue())

    def test_pool_example_json_loads(self) -> None:
        example = Path(__file__).resolve().parents[1] / "pool.example.json"
        classes = pool.load_pool(example)
        self.assertEqual(set(classes), {"main", "seed"})
        self.assertEqual(len(classes["main"]), 2)
        self.assertEqual(len(classes["seed"]), 1)


if __name__ == "__main__":
    unittest.main()
