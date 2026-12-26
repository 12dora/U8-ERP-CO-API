"""dev run：启动模拟桥（或改连真实桥）和 API，准备开发用的密钥。文件都放在仓库的 .dev/ 目录，不进版本库。"""

from __future__ import annotations

import argparse
import getpass
import json
import os
import secrets
import signal
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from pathlib import Path

from u8co_api import connect_file, secure_files

HOST = "127.0.0.1"
DEFAULT_PORT = 8080
DEFAULT_BRIDGE_PORT = 18090
START_SECONDS = 40
STOP_SECONDS = 10


class DevError(Exception):
    """说明原因后退出，不打印调用栈。"""


@dataclass(frozen=True)
class Target:
    """API 要连的桥。folder 放它的共享密钥、开发密钥和信任配置；模拟桥和每个真实桥各用一个目录。"""

    folder: Path
    url: str
    accounts: tuple[str, ...]
    read_only: tuple[str, ...]
    simulated: bool

    @property
    def secret_file(self) -> Path:
        return self.folder / "bridge-secret"


def run(root: Path, args: argparse.Namespace) -> int:
    _require_free(args.port, "--port")
    if args.bridge:
        target = _from_file(root, Path(args.bridge))
    else:
        _require_free(args.bridge_port, "--bridge-port")
        target = _simulated(root, args.bridge_port)
    env = _api_env(target, args.port)
    _dev_trust(Path(env["U8CO_TRUST_FILE"]))
    token = _dev_key(target, env)
    signal.signal(signal.SIGTERM, _interrupt)
    children: list[subprocess.Popen] = []
    try:
        if target.simulated:
            children.append(_start_simulator(root, target, args.bridge_port))
            _wait(f"{target.url}/v1/health", children)
        children.append(_start_api(root, env, args.port))
        _wait(f"http://{HOST}:{args.port}/healthz", children)
        print(_banner(target, args.port, token), flush=True)
        while all(child.poll() is None for child in children):
            time.sleep(0.5)
        raise DevError("有一个进程已退出，原因见上面的输出")
    except KeyboardInterrupt:
        return 0
    finally:
        _stop(children)


def _simulated(root: Path, port: int) -> Target:
    target = Target(_folder(root, "simulated"), f"http://{HOST}:{port}/u8co", ("801", "802"), (), True)
    if not target.secret_file.exists():
        _save(target.secret_file, secrets.token_hex(32))
    return target


def _from_file(root: Path, path: Path) -> Target:
    connection = _connection(path)
    if not connection.accounts:
        raise DevError("连接文件里没有账套")
    url = connection.bridge_url
    name = "".join(ch if ch.isalnum() else "-" for ch in url.split("://")[-1])
    target = Target(_folder(root, name), url, connection.accounts, connection.read_only_accounts, False)
    _save(target.secret_file, connection.secret)
    return target


def _connection(path: Path) -> connect_file.Connection:
    """格式和校验归 u8co_api.connect_file；文件受口令保护时现场问口令。"""
    try:
        try:
            return connect_file.read(str(path))
        except connect_file.PasswordRequired:
            return connect_file.read(str(path), getpass.getpass("连接文件口令（输入不回显）: "))
    except connect_file.ConnectFileError as exc:
        raise DevError(str(exc)) from exc
    except EOFError:
        raise DevError("连接文件受口令保护，没有读到口令") from None


def _save(path: Path, text: str) -> None:
    secure_files.write(str(path), text.encode("ascii"))


def _folder(root: Path, name: str) -> Path:
    folder = root / ".dev" / name
    folder.mkdir(parents=True, exist_ok=True)
    return folder


def _api_env(target: Target, port: int) -> dict[str, str]:
    # 本机可能设有正式环境的 U8CO_*，一律不带进来。
    env = {key: value for key, value in os.environ.items() if not key.upper().startswith("U8CO_")}
    env.update(
        PYTHONUTF8="1",
        U8CO_BRIDGE_URL=target.url,
        U8CO_BRIDGE_SECRET_FILE=str(target.secret_file),
        U8CO_ACCOUNTS=",".join(target.accounts),
        U8CO_READONLY_ACCOUNTS=",".join(target.read_only),
        U8CO_KEYS_FILE=str(target.folder / "keys.json"),
        # 不设时 API 读缺省路径上本机正式环境的信任配置。
        U8CO_TRUST_FILE=str(target.folder / "trust.json"),
        # 写文件，不和服务的输出混在一起。
        U8CO_AUDIT_LOG=str(target.folder / "audit.jsonl"),
        U8CO_RPM="600",
        U8CO_API_HOST=HOST,
        U8CO_API_PORT=str(port),
    )
    return env


def _dev_trust(path: Path) -> None:
    """开发用的信任配置缺省为空；已有的保留。"""
    if not path.exists():
        path.write_text("[]\n", encoding="ascii")


def _dev_key(target: Target, env: dict[str, str]) -> str:
    """开发密钥只建一次，之后每次启动沿用。"""
    saved = target.folder / "api-key"
    if saved.exists() and Path(env["U8CO_KEYS_FILE"]).exists():
        return saved.read_text(encoding="ascii")
    command = [sys.executable, "-m", "u8co_api", "keys", "create", "--name", "dev", "--accounts", "all"]
    made = subprocess.run([*command, "--write", "--json"], env=env, capture_output=True, text=True, check=False)
    if made.returncode != 0:
        raise DevError(f"开发密钥没有建成：{made.stdout}{made.stderr}")
    token = json.loads(made.stdout)["token"]
    _save(saved, token)
    return token


def _start_simulator(root: Path, target: Target, port: int) -> subprocess.Popen:
    command = [sys.executable, "-m", "co.simbridge", "--port", str(port), "--secret-file", str(target.secret_file)]
    return subprocess.Popen(command, cwd=root, env={**os.environ, "PYTHONUTF8": "1"})


def _start_api(root: Path, env: dict[str, str], port: int) -> subprocess.Popen:
    command = [sys.executable, "-m", "uvicorn", "u8co_api.main:create_app", "--factory", "--host", HOST]
    command += ["--port", str(port), "--no-proxy-headers", "--reload", "--reload-dir", "u8co_api"]
    return subprocess.Popen(command, cwd=root / "api", env=env)


def _wait(url: str, children: list[subprocess.Popen]) -> None:
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    deadline = time.monotonic() + START_SECONDS
    while time.monotonic() < deadline:
        if any(child.poll() is not None for child in children):
            raise DevError("进程启动后退出，原因见上面的输出")
        try:
            with opener.open(url, timeout=2):
                return
        except (urllib.error.URLError, OSError):
            time.sleep(0.2)
    raise DevError(f"{START_SECONDS} 秒内没有应答：{url}")


def _banner(target: Target, port: int, token: str) -> str:
    base = f"http://{HOST}:{port}"
    if target.simulated:
        bridge = "模拟桥（数据是假的，不连 U8）"
        login = '"acc":"801","operator":"op001","password":"demo"'
    else:
        bridge = f"真实桥 {target.url}，账套 {'、'.join(target.accounts)}：写入会改变 U8 数据"
        login = f'"acc":"{target.accounts[0]}","operator":"…","password":"…"'
    example = (
        f"curl -s {base}/v1/co/vouchers/list -H 'Authorization: Bearer {token}' "
        f"-H 'Content-Type: application/json' -d '{{{login},\"type\":\"sale_order\"}}'"
    )
    return f"""
API     {base}（改 api/u8co_api 后自动重新加载）
桥      {bridge}
密钥    {token}
示例    {example}
审计    {target.folder / "audit.jsonl"}
按 Ctrl+C 停止。
"""


def _require_free(port: int, option: str) -> None:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        if sys.platform != "win32":
            probe.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        try:
            probe.bind((HOST, port))
        except (OSError, OverflowError) as exc:
            raise DevError(f"端口 {port} 不能使用，请用 {option} 换一个") from exc


def _interrupt(_number: int, _frame: object) -> None:
    raise KeyboardInterrupt


def _stop(children: list[subprocess.Popen]) -> None:
    for child in reversed(children):
        if child.poll() is None:
            _end(child)


def _end(child: subprocess.Popen) -> None:
    if sys.platform == "win32":
        # 自动重新加载的工作进程是子进程，要连同它一起结束。
        subprocess.run(["taskkill", "/T", "/F", "/PID", str(child.pid)], capture_output=True, check=False)
    else:
        child.terminate()
    try:
        child.wait(STOP_SECONDS)
    except subprocess.TimeoutExpired:
        child.kill()
