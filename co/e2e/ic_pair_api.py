"""ic_pair 用的本机 API：从当前检出起一个 u8co-api 子进程，只监听 127.0.0.1，按账套分流到两条通道的桥。

临时目录（0700）里放分流、对照、信任三份配置和子进程日志，文件都是 0600，停止时整个目录删除。
桥密钥不复制，分流文件只写通道配置里原有密钥文件的路径。令牌的私钥只在本进程内存里；公钥由本进程的回环 HTTP 服务提供。
令牌只含这两个账套（写入，以及对账要用的经营管理权限），信任项的 accounts 也只写这两个。
"""

from __future__ import annotations

import base64
import http.server
import json
import os
import secrets
import shutil
import socket
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import NamedTuple

from co.e2e.cases import scrub_text

API_DIR = Path(__file__).resolve().parents[2] / "api"
_NAME = "ic-pair"
_ISSUER = "https://ic-pair.example.com"
_AUDIENCE = "u8co-ic-pair"
_LOOPBACK = "127.0.0.1"
_TOKEN_SECONDS = 4 * 3600
_START_SECONDS = 90
_STOP_SECONDS = 20
_CALL_SECONDS = 300
_LOG_TAIL = 200_000
# 启动参数与 u8co_api.main.main 相同，只是监听套接字用本进程传下去的文件描述符。
_MAIN = (
    "import sys, uvicorn; from u8co_api.main import shutdown_grace; "
    "uvicorn.run('u8co_api.main:create_app', factory=True, fd=int(sys.argv[1]), "
    "timeout_graceful_shutdown=shutdown_grace(), proxy_headers=False)"
)
# 子进程不继承这些：别的 U8CO_* 会改变 API 的行为，代理会截走回环请求。
_DROP = frozenset(("VIRTUAL_ENV", "PYTHONPATH", "PYTHONHOME"))


class Endpoint(NamedTuple):
    """一条通道的桥。"""

    acc: str
    url: str
    secret_file: str


def _b64(raw: bytes) -> str:
    return base64.urlsafe_b64encode(raw).rstrip(b"=").decode("ascii")


def _number(value: int) -> str:
    return _b64(value.to_bytes((value.bit_length() + 7) // 8, "big"))


class Signer:
    """本次运行专用的 RS256 密钥对。"""

    def __init__(self) -> None:
        from cryptography.hazmat.primitives.asymmetric import rsa

        self._key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        self.kid = secrets.token_hex(8)

    def jwks(self) -> dict:
        public = self._key.public_key().public_numbers()
        return {"keys": [{"kty": "RSA", "use": "sig", "alg": "RS256", "kid": self.kid, "n": _number(public.n), "e": _number(public.e)}]}

    def token(self, accounts: list[str]) -> str:
        from cryptography.hazmat.primitives import hashes
        from cryptography.hazmat.primitives.asymmetric import padding

        now = int(time.time())
        claims = {"iss": _ISSUER, "aud": _AUDIENCE, "azp": _NAME, "iat": now, "exp": now + _TOKEN_SECONDS,
                  "u8co_write": True, "u8co_mgmt": True, "u8co_accounts": accounts}
        head = {"alg": "RS256", "typ": "JWT", "kid": self.kid}
        text = ".".join(_b64(json.dumps(part, separators=(",", ":")).encode("utf-8")) for part in (head, claims))
        return text + "." + _b64(self._key.sign(text.encode("ascii"), padding.PKCS1v15(), hashes.SHA256()))


class KeyServer:
    """回环地址上的 JWKS，只答 /jwks.json。"""

    def __init__(self, document: dict) -> None:
        body = json.dumps(document).encode("utf-8")

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self) -> None:
                found = self.path == "/jwks.json"
                self.send_response(200 if found else 404)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body) if found else 0))
                self.end_headers()
                if found:
                    self.wfile.write(body)

            def log_message(self, format: str, *args: object) -> None:
                return

        self._server = http.server.ThreadingHTTPServer((_LOOPBACK, 0), Handler)
        self.url = f"http://{_LOOPBACK}:{self._server.server_address[1]}/jwks.json"
        threading.Thread(target=self._server.serve_forever, name="ic-pair-jwks", daemon=True).start()

    def close(self) -> None:
        self._server.shutdown()
        self._server.server_close()


def trust_entry(jwks_url: str, accounts: list[str]) -> dict:
    return {"name": _NAME, "issuer": _ISSUER, "audience": _AUDIENCE, "jwks_url": jwks_url,
            "accounts_claim": "u8co_accounts", "mgmt_claim": "u8co_mgmt", "accounts": accounts}


def routes_doc(ends: tuple[Endpoint, ...]) -> dict:
    return {"routes": [{"accounts": [end.acc], "url": end.url, "secret_file": str(Path(end.secret_file).resolve())} for end in ends]}


def write_private(path: Path, data: object) -> Path:
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as handle:
        json.dump(data, handle, ensure_ascii=False)
    return path


def clean_env(base: dict[str, str]) -> dict[str, str]:
    return {key: value for key, value in base.items()
            if key not in _DROP and not key.upper().startswith("U8CO_") and not key.lower().endswith("_proxy")}


def api_python() -> str:
    """api/uv.lock 对应环境的解释器；没装依赖时由 uv 装好（这一步保留代理变量，供 uv 下载用）。"""
    uv = shutil.which("uv")
    if uv is None:
        raise RuntimeError("找不到 uv，无法准备 API 的运行环境")
    env = {key: value for key, value in os.environ.items() if key not in _DROP}
    argv = [uv, "run", "--quiet", "--frozen", "--no-dev", "python", "-c", "import sys; print(sys.executable)"]
    done = subprocess.run(argv, cwd=API_DIR, env=env, check=False, capture_output=True, text=True, timeout=600)
    lines = done.stdout.strip().splitlines()
    if done.returncode != 0 or not lines:
        raise RuntimeError("准备 API 的运行环境失败：" + done.stderr.strip()[-200:])
    return lines[-1]


def _listen() -> socket.socket:
    """回环空闲端口上的监听套接字。本进程一直持有、子进程继承：收口令和令牌的端口别的进程占不到。"""
    sock = socket.socket()
    sock.bind((_LOOPBACK, 0))
    sock.listen()
    return sock


class LocalApi:
    def __init__(self, ends: tuple[Endpoint, ...], ic_map: dict, timezone: str, needles: list[str]) -> None:
        self.ends, self.ic_map, self.timezone = ends, ic_map, timezone
        # 令牌一生成就加进 needles，之后的报告和日志都擦掉它。
        self.needles = needles
        self.folder: Path | None = None
        self.base = ""
        self._token = ""
        self._keys: KeyServer | None = None
        self._sock: socket.socket | None = None
        self._child: subprocess.Popen | None = None
        self._opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    # ---- 启停 ----

    def start(self) -> None:
        self.folder = Path(tempfile.mkdtemp(prefix="u8co-ic-pair-"))
        accounts = [end.acc for end in self.ends]
        signer = Signer()
        self._token = signer.token(accounts)
        self.needles.append(self._token)
        self._keys = KeyServer(signer.jwks())
        self._sock = _listen()
        self.base = f"http://{_LOOPBACK}:{self._sock.getsockname()[1]}"
        env = self._env(self.folder, self._keys.url)
        fd = self._sock.fileno()
        log = os.open(self.folder / "api.log", os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        try:
            # 单独的会话：终端的 Ctrl-C 不直接打断子进程，由本进程按顺序停。
            self._child = subprocess.Popen([api_python(), "-c", _MAIN, str(fd)], cwd=API_DIR, env=env, stdin=subprocess.DEVNULL,
                                           stdout=log, stderr=log, start_new_session=True, pass_fds=(fd,))
        finally:
            os.close(log)
        self._wait_ready()

    def _env(self, folder: Path, jwks_url: str) -> dict[str, str]:
        accounts = [end.acc for end in self.ends]
        env = clean_env(dict(os.environ))
        env.update(
            U8CO_ACCOUNTS=",".join(accounts),
            U8CO_BRIDGE_URL=self.ends[0].url,
            U8CO_BRIDGE_SECRET_FILE=str(Path(self.ends[0].secret_file).resolve()),
            U8CO_BRIDGE_ROUTES_FILE=str(write_private(folder / "routes.json", routes_doc(self.ends))),
            U8CO_IC_MAP_FILE=str(write_private(folder / "ic-map.json", self.ic_map)),
            U8CO_TRUST_FILE=str(write_private(folder / "trust.json", [trust_entry(jwks_url, accounts)])),
            U8CO_TIMEZONE=self.timezone,
            U8CO_SHUTDOWN_GRACE="10",
        )
        return env

    def _wait_ready(self) -> None:
        deadline = time.monotonic() + _START_SECONDS
        while time.monotonic() < deadline:
            if self._child is None or self._child.poll() is not None:
                raise RuntimeError("API 子进程没有起来：" + self.log_text()[-300:].strip())
            try:
                with self._opener.open(self.base + "/healthz", timeout=5) as reply:
                    body = json.loads(reply.read())
            except (OSError, ValueError):
                time.sleep(0.3)
                continue
            if body.get("configured") is not True:
                raise RuntimeError("API 的桥配置不完整")
            return
        raise RuntimeError(f"API 子进程 {_START_SECONDS} 秒内没有就绪")

    def log_text(self) -> str:
        path = self.folder / "api.log" if self.folder is not None else None
        if path is None or not path.is_file():
            return ""
        return scrub_text(path.read_text(encoding="utf-8", errors="replace")[-_LOG_TAIL:], self.needles)

    def stop(self) -> str:
        """停子进程、删临时目录、放掉端口、停公钥服务；返回擦掉密钥的子进程日志。没启动过也可以调。"""
        try:
            self._stop_child()
            return self.log_text()
        finally:
            self._release()

    def _release(self) -> None:
        if self.folder is not None:
            shutil.rmtree(self.folder, ignore_errors=True)
            self.folder = None
        if self._sock is not None:
            # 端口放掉后不再往这个地址发请求。
            self.base = ""
            self._sock.close()
            self._sock = None
        if self._keys is not None:
            self._keys.close()
            self._keys = None

    def _stop_child(self) -> None:
        child, self._child = self._child, None
        if child is None or child.poll() is not None:
            return
        child.terminate()
        try:
            child.wait(_STOP_SECONDS)
        except subprocess.TimeoutExpired:
            child.kill()
            child.wait(_STOP_SECONDS)

    # ---- 调用 ----

    def call(self, path: str, body: dict, key: str = "") -> tuple[int, dict]:
        """POST 一次；失败响应返回（状态, error 对象）。key 是 Idempotency-Key。"""
        if self._child is not None and self._child.poll() is not None:
            # 端口还在本进程手里，子进程退出后请求没人接，会一直等到超时。
            raise RuntimeError("API 子进程已退出")
        headers = {"Authorization": "Bearer " + self._token, "Content-Type": "application/json"}
        if key:
            headers["Idempotency-Key"] = key
        request = urllib.request.Request(self.base + path, json.dumps(body).encode("utf-8"), headers, method="POST")
        try:
            with self._opener.open(request, timeout=_CALL_SECONDS) as reply:
                return int(reply.status), _object(reply.read())
        except urllib.error.HTTPError as exc:
            with exc:
                error = _object(exc.read()).get("error")
            return exc.code, error if isinstance(error, dict) else {}


def _object(raw: bytes) -> dict:
    try:
        data = json.loads(raw)
    except ValueError:
        return {}
    return data if isinstance(data, dict) else {}
