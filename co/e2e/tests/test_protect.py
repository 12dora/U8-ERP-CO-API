"""正式桥保护 co/e2e/protect.py 与各调用点守卫。不连接服务器。"""

from __future__ import annotations

import contextlib
import io
import json
import os
import socket
import tempfile
import unittest
from dataclasses import replace
from pathlib import Path
from unittest import mock

from co.e2e import bridge_job, engine, flow, guard, insession, lane, lanelock, protect, session_extend, session_ops, settings, wpolicy
from co.e2e.context import Run
from co.e2e.markers import write_linux_marker
from co.e2e.settings import ConfigError
from co.e2e.tests import support
from co.probe import comprobe


class _BoomRemote:
    def __init__(self) -> None:
        self.calls: list[str] = []

    def ensure_dirs(self):
        self.calls.append("ensure_dirs")
        raise AssertionError("不应调用 ensure_dirs")

    def assert_idle(self):
        self.calls.append("assert_idle")
        raise AssertionError("不应调用 assert_idle")

    def run_body(self, body: str, timeout: int):
        del body, timeout
        self.calls.append("run_body")
        raise AssertionError("不应调用 run_body")

    def run_script(self, name: str, named: dict | None, timeout: int):
        del named, timeout
        self.calls.append(name)
        raise AssertionError("不应调用远端脚本：" + name)

    def run_fixed(self, command: str, timeout: int):
        del timeout
        self.calls.append(command)
        raise AssertionError("不应调用远端命令：" + command)

    def upload(self, local: Path, remote_win: str) -> None:
        del local, remote_win
        self.calls.append("upload")
        raise AssertionError("不应上传文件")

    def upload_many(self, paths: list[Path], remote_dir_win: str) -> None:
        del paths, remote_dir_win
        self.calls.append("upload_many")
        raise AssertionError("不应批量上传文件")


def _write_cfg(path: Path, data: dict) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    return path


def _prod_dict() -> dict:
    data = support.sample_dict()
    data["server"]["host"] = "192.0.2.10"
    data["bridge"]["service_name"] = "u8co-prod"
    data["bridge"]["root"] = r"C:\ProgramData\U8Co\u8co-prod"
    data["bridge"]["port"] = 18089
    data["bridge"]["url"] = "http://192.0.2.10:18089/u8co"
    return data


def _safe_lane_dict() -> dict:
    data = support.lane_dict("802")
    data["server"]["host"] = "192.0.2.10"
    data["bridge"]["service_name"] = "u8co-802"
    data["bridge"]["root"] = r"C:\ProgramData\U8Co\u8co-802"
    data["bridge"]["port"] = 18090
    data["bridge"]["url"] = "http://192.0.2.10:18090/u8co"
    return data


def _gai(ip: str) -> list[tuple]:
    return [(socket.AF_INET, socket.SOCK_STREAM, 6, "", (ip, 0))]


class ProtectRuleTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        support.install()

    def tearDown(self) -> None:
        support.reset()
        self.tmp.cleanup()

    def test_missing_default_and_empty_sentinel_are_unprotected(self) -> None:
        fake_home = self.root / "empty-home"
        env = {k: v for k, v in os.environ.items() if k != protect.ENV_RELEASE_CONFIG}
        env["HOME"] = str(fake_home)
        with mock.patch.dict(os.environ, env, clear=True):
            protect.assert_unprotected(settings.from_dict(_prod_dict()))

        # 即使默认路径存在，显式空串哨兵也表示不保护（测试隔离）。
        _write_cfg(fake_home / ".config" / "u8co" / "release.json", _prod_dict())
        env[protect.ENV_RELEASE_CONFIG] = protect.DISABLED_SENTINEL
        with mock.patch.dict(os.environ, env, clear=True):
            protect.assert_unprotected(settings.from_dict(_prod_dict()))

    def test_explicit_env_missing_file_raises_fail_closed(self) -> None:
        missing = self.root / "missing-release.json"
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(missing)}):
            with self.assertRaises(ConfigError) as caught:
                protect.assert_unprotected(settings.from_dict(_safe_lane_dict()))
        self.assertIn(protect.ENV_RELEASE_CONFIG, str(caught.exception))

    def test_bad_file_raises_fail_closed(self) -> None:
        bad = self.root / "bad-release.json"
        bad.write_text("{not valid json", encoding="utf-8")
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(bad)}):
            with self.assertRaises(ConfigError):
                protect.assert_unprotected(settings.from_dict(_safe_lane_dict()))

    def test_match_by_service_root_port_remote_root_or_task_prefix(self) -> None:
        rel = _write_cfg(self.root / "release.json", _prod_dict())
        want = "目标是正式桥（服务 u8co-prod）：正式桥只能用 python -m co.e2e.release 部署"
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(rel)}):
            by_svc = _safe_lane_dict()
            by_svc.pop("lane", None)
            by_svc["bridge"]["service_name"] = "U8CO-PROD"
            with self.assertRaises(RuntimeError) as caught:
                protect.assert_unprotected(settings.from_dict(by_svc))
            self.assertEqual(str(caught.exception), want)

            by_root = _safe_lane_dict()
            by_root.pop("lane", None)
            by_root["bridge"]["root"] = r"c:\programdata\u8co\u8co-prod"
            with self.assertRaises(RuntimeError) as caught:
                protect.assert_unprotected(settings.from_dict(by_root))
            self.assertEqual(str(caught.exception), want)
            trailing = replace(settings.from_dict(by_root), bridge_root="c:\\programdata\\u8co\\u8co-prod\\")
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(trailing)

            by_port = _safe_lane_dict()
            by_port.pop("lane", None)
            by_port["bridge"]["port"] = 18089
            by_port["bridge"]["url"] = "http://192.0.2.10:18089/u8co"
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.from_dict(by_port))

            by_remote_root = _safe_lane_dict()
            by_remote_root.pop("lane", None)
            by_remote_root["server"]["remote_root"] = r"c:\programdata\u8co\u8co-e2e"
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.from_dict(by_remote_root))
            trailing_rr = replace(settings.from_dict(by_remote_root), remote_root="c:\\programdata\\u8co\\u8co-e2e\\")
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(trailing_rr)

            by_task = _safe_lane_dict()
            by_task.pop("lane", None)
            by_task["snapshot"]["task_prefix"] = "U8CO-E2E"
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.from_dict(by_task))

            # 同主机但全部标识互不相同 → 放行
            protect.assert_unprotected(settings.from_dict(_safe_lane_dict()))

    def test_different_host_rules_and_service_plus_root_match(self) -> None:
        rel = _write_cfg(self.root / "release.json", _prod_dict())
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(rel)}),
            mock.patch.object(lane.socket, "getaddrinfo", side_effect=OSError("no dns")),
        ):
            # 不同主机且仅服务名相同（桥目录不同）→ 不受保护
            only_svc = _safe_lane_dict()
            only_svc.pop("lane", None)
            only_svc["server"]["host"] = "192.0.2.20"
            only_svc["bridge"]["url"] = "http://192.0.2.20:18090/u8co"
            only_svc["bridge"]["service_name"] = "u8co-prod"
            protect.assert_unprotected(settings.from_dict(only_svc))

            # 服务名和桥目录同时相同 → 即使主机不同也受保护
            both = _prod_dict()
            both["server"]["host"] = "192.0.2.20"
            both["bridge"]["url"] = "http://192.0.2.20:18089/u8co"
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.from_dict(both))

    def test_host_aliases_via_bridge_url_and_getaddrinfo(self) -> None:
        rel = _write_cfg(self.root / "release.json", _prod_dict())
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(rel)}):
            # 1) server.host 不同但 bridge.url 的主机命中正式主机
            via_url = _safe_lane_dict()
            via_url.pop("lane", None)
            via_url["server"]["host"] = "u8-alias.example.com"
            via_url["bridge"]["port"] = 18089
            via_url["bridge"]["url"] = "http://192.0.2.10:18089/u8co"
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.from_dict(via_url))

            # 2) DNS 别名解析到同一 IP（getaddrinfo 重叠）
            via_dns = _safe_lane_dict()
            via_dns.pop("lane", None)
            via_dns["server"]["host"] = "u8-alias.example.com"
            via_dns["bridge"]["port"] = 18089
            via_dns["bridge"]["url"] = "http://u8-alias.example.com:18089/u8co"

            def fake_gai(host: str, port):
                del port
                if host in ("u8-alias.example.com", "192.0.2.10"):
                    return _gai("192.0.2.10")
                raise OSError("unknown")

            lane.resolve_host.cache_clear()
            with mock.patch.object(lane.socket, "getaddrinfo", side_effect=fake_gai):
                with self.assertRaises(RuntimeError):
                    protect.assert_unprotected(settings.from_dict(via_dns))

            # 3) 解析失败退回字符串比对（不崩溃、不同字符串则放行）
            lane.resolve_host.cache_clear()
            with mock.patch.object(lane.socket, "getaddrinfo", side_effect=socket.gaierror("offline")):
                protect.assert_unprotected(settings.from_dict(via_dns))

    def test_release_scope_allows_and_restores_on_exit_and_error(self) -> None:
        rel = _write_cfg(self.root / "release.json", _prod_dict())
        cfg = settings.from_dict(_prod_dict())
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(rel)}):
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(cfg)
            with protect.release_scope():
                protect.assert_unprotected(cfg)
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(cfg)
            with self.assertRaises(ValueError):
                with protect.release_scope():
                    protect.assert_unprotected(cfg)
                    raise ValueError("boom")
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(cfg)

    def test_default_path_reads_home_config(self) -> None:
        fake_home = self.root / "home"
        _write_cfg(fake_home / ".config" / "u8co" / "release.json", _prod_dict())
        env = {k: v for k, v in os.environ.items() if k != protect.ENV_RELEASE_CONFIG}
        env["HOME"] = str(fake_home)
        with mock.patch.dict(os.environ, env, clear=True):
            self.assertEqual(protect.release_config_path(), fake_home / ".config" / "u8co" / "release.json")
            with self.assertRaises(RuntimeError):
                protect.assert_unprotected(settings.from_dict(_prod_dict()))

    def test_local_hash_catches_value_error(self) -> None:
        with mock.patch.object(bridge_job, "source_hash", side_effect=ValueError("bad res")):
            self.assertEqual(bridge_job.local_hash(), "")


class CallSiteGuardTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        prod = _prod_dict()
        prod["report"]["dir"] = str(self.root / "reports")
        self.rel = _write_cfg(self.root / "release.json", prod)
        support.install(settings.from_dict(prod))

    def tearDown(self) -> None:
        support.reset()
        self.tmp.cleanup()

    def _ctx(self) -> tuple[Run, _BoomRemote]:
        remote = _BoomRemote()
        run_dir = self.root / "run"
        run_dir.mkdir(exist_ok=True)
        return Run(False, run_dir, remote), remote  # type: ignore[arg-type]

    def test_core_call_sites_refuse_without_remote_calls(self) -> None:
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.rel)}):
            for name, func in (
                ("deploy_service", bridge_job.deploy_service),
                ("prepare_tree", flow.prepare_tree),
                ("stop_service", flow.stop_service),
                ("start_service", flow.start_service),
                ("start_if_idle", guard.start_if_idle),
            ):
                with self.subTest(call_site=name):
                    ctx, remote = self._ctx()
                    with self.assertRaises(RuntimeError) as caught:
                        func(ctx)
                    self.assertIn("python -m co.e2e.release", str(caught.exception))
                    self.assertEqual(remote.calls, [])

    def test_session_and_backup_guards_refuse_before_ssh(self) -> None:
        run_dir = self.root / "sess"
        run_dir.mkdir()
        write_linux_marker({"report_dir": str(run_dir), "owner": "session", "watchdog_min": 60})
        remote = _BoomRemote()
        with mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.rel)}):
            with self.assertRaises(RuntimeError):
                session_ops.deploy_session(remote=remote)  # type: ignore[arg-type]
            with self.assertRaises(RuntimeError):
                insession.check_session(remote, {"report_dir": str(run_dir)}, 20)  # type: ignore[arg-type]
            with self.assertRaises(RuntimeError):
                session_extend.extend_session(60, remote=remote)  # type: ignore[arg-type]
            with self.assertRaises(RuntimeError):
                wpolicy.write_policy(remote, b"{}")
            with (
                mock.patch.object(comprobe, "remote_ssh", side_effect=AssertionError("不应 SSH")),
                self.assertRaises(RuntimeError),
            ):
                comprobe.build()

            # run_in_session 入口返回 2（拒绝）并只打印一行清晰提示，不抛 traceback、不误报 BUSY、不发 SSH。
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = insession.run_in_session({"cases": "", "jobs": 1, "force_deploy": False}, 20, remote=remote)  # type: ignore[arg-type]
            self.assertEqual(code, 2)
            lines = out.getvalue().strip().splitlines()
            self.assertEqual(len(lines), 1)
            self.assertIn("python -m co.e2e.release", lines[0])
            self.assertNotIn(lanelock._BUSY_EXCLUSIVE, lines[0])
        self.assertEqual(remote.calls, [])

    def test_engine_run_refuses_before_open_run_without_ssh(self) -> None:
        with (
            mock.patch.dict(os.environ, {protect.ENV_RELEASE_CONFIG: str(self.rel)}),
            mock.patch.object(engine, "open_run", side_effect=AssertionError("不应调用 open_run")),
            mock.patch.object(flow, "make_remote", side_effect=AssertionError("不应建立远端连接")),
        ):
            for dry_run in (False, True):
                with self.subTest(dry_run=dry_run), self.assertRaises(RuntimeError) as caught:
                    engine.run(dry_run)
                self.assertIn("python -m co.e2e.release", str(caught.exception))


if __name__ == "__main__":
    unittest.main()
