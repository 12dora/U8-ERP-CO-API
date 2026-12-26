"""开发命令 scripts/dev：启动 API 和模拟桥、测试路径的分配、连接文件。"""

import json
import os
import signal
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.append(str(ROOT / "scripts" / "dev"))

import dev  # noqa: E402  scripts/dev 要先加进 sys.path
import running  # noqa: E402

from u8co_api import connect_file  # noqa: E402


def _free_port() -> int:
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


def _until_ready(process: subprocess.Popen) -> str:
    """读到横幅，返回其中的密钥。"""
    for line in process.stdout:
        if line.startswith("密钥"):
            return line.split()[1]
    raise AssertionError(f"没有启动，退出码 {process.wait()}")


@pytest.mark.skipif(sys.platform == "win32", reason="Windows 上由 scripts/ci/smoke-dev.ps1 检查")
def test_run_serves_the_simulated_bridge_and_stops_cleanly():
    port, bridge_port = _free_port(), _free_port()
    command = [sys.executable, str(ROOT / "scripts" / "dev" / "dev.py"), "run"]
    command += ["--port", str(port), "--bridge-port", str(bridge_port)]
    # 本机的正式环境变量不能影响开发环境。
    env = {**os.environ, "U8CO_ENABLED": "0", "U8CO_ACCOUNTS": "999", "PYTHONUTF8": "1"}
    process = subprocess.Popen(command, env=env, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, encoding="utf-8")
    try:
        token = _until_ready(process)
        request = urllib.request.Request(f"http://127.0.0.1:{port}/v1/co/health")
        request.add_header("Authorization", f"Bearer {token}")
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        with opener.open(request, timeout=10) as reply:
            assert json.load(reply)["simulated"] is True
    finally:
        process.send_signal(signal.SIGTERM)
        process.stdout.close()
        assert process.wait(30) == 0
    for used in (port, bridge_port):
        _wait_closed(used)


def _wait_closed(port: int) -> None:
    for _ in range(50):
        with socket.socket() as probe:
            if probe.connect_ex(("127.0.0.1", port)) != 0:
                return
        time.sleep(0.1)
    raise AssertionError(f"端口 {port} 仍有进程监听")


def test_the_development_api_has_its_own_trust_file(tmp_path):
    target = running.Target(tmp_path, "http://127.0.0.1:1/u8co", ("801",), (), True)
    path = Path(running._api_env(target, 8080)["U8CO_TRUST_FILE"])
    running._dev_trust(path)
    assert path.parent == tmp_path and json.loads(path.read_text(encoding="ascii")) == []
    path.write_text('[{"name": "kept"}]', encoding="ascii")
    running._dev_trust(path)
    assert "kept" in path.read_text(encoding="ascii")


def test_busy_port_is_reported():
    with socket.socket() as taken:
        taken.bind(("127.0.0.1", 0))
        taken.listen()
        with pytest.raises(running.DevError, match="--port"):
            running._require_free(taken.getsockname()[1], "--port")


@pytest.mark.parametrize("password", ["", "test-password"])
def test_connection_file(tmp_path, monkeypatch, password):
    path = tmp_path / "test.u8co-connect"
    url, secret = "http://192.0.2.10:18089/u8co", "22" * 32
    connect_file.write(str(path), connect_file.Connection(url, secret, ("801", "802"), ("802",)), password)
    monkeypatch.setattr(running.getpass, "getpass", lambda _prompt: password)
    target = running._from_file(tmp_path, path)
    env = running._api_env(target, 8080)
    assert (env["U8CO_BRIDGE_URL"], env["U8CO_ACCOUNTS"], env["U8CO_READONLY_ACCOUNTS"]) == (url, "801,802", "802")
    assert target.secret_file.read_text() == secret
    assert "会改变 U8 数据" in running._banner(target, 8080, "k")


def test_bad_connection_file(tmp_path, monkeypatch):
    path = tmp_path / "test.u8co-connect"
    path.write_text("[]", encoding="utf-8")
    with pytest.raises(running.DevError, match="不是连接文件"):
        running._from_file(tmp_path, path)
    connect_file.write(str(path), connect_file.Connection("http://192.0.2.10/u8co", "22" * 32, ("801",)), "right")
    monkeypatch.setattr(running.getpass, "getpass", lambda _prompt: "wrong")
    with pytest.raises(running.DevError, match="口令不正确"):
        running._from_file(tmp_path, path)


def test_bridge_arguments_pass_through_unchanged(monkeypatch):
    seen = []
    monkeypatch.setattr(dev, "_dev_ps1", lambda *args: seen.append(args) or 0)
    words = ["bridge", "up", "-Accounts", "998,801", "-Json", "-U8Home", "D:\\U8SOFT"]
    assert dev.main(words) == 0
    assert seen == [tuple(words)]


@pytest.mark.skipif(sys.platform == "win32", reason="Windows 上会真的执行")
@pytest.mark.parametrize("command", [["bridge", "up", "-Accounts", "998"], ["build-bridge"]])
def test_bridge_commands_need_windows(capsys, command):
    assert dev.main(command) == 1
    assert "只能在 Windows" in capsys.readouterr().err


def test_paths_go_to_their_suite():
    plan = dev._plan(["api/tests/test_smell.py", "co/client/tests/test_u8co_client.py::X", "mcp/tests"])
    assert plan == {
        "api": ["api/tests/test_smell.py"],
        "co": ["co/client/tests/test_u8co_client.py::X"],
        "mcp": ["mcp/tests"],
    }
    for wrong in ("docs/testing.md", "api/tests/none.py", "../"):
        with pytest.raises(running.DevError):
            dev._plan([wrong])


def test_default_suites_exist():
    assert all((ROOT / folder).is_dir() for spec in dev.SUITES.values() for folder in spec[2])
