"""模拟桥的 HTTP 层。监听地址固定为本机回环，不提供修改的参数。"""

from __future__ import annotations

import json
import os
from decimal import Decimal
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from co.simbridge.app import PREFIX, Simulator
from co.simbridge.errors import SimError, bad, missing
from co.simbridge.wire import Gate, signed

HOST = "127.0.0.1"
BODY_MAX = 8 * 1024 * 1024


class SimServer(ThreadingHTTPServer):
    daemon_threads = True
    # Windows 上 SO_REUSEADDR 允许两个进程监听同一端口。
    allow_reuse_address = os.name != "nt"

    def __init__(self, sim: Simulator, gate: Gate, port: int) -> None:
        self.sim = sim
        self.gate = gate
        super().__init__((HOST, port), _Handler)


def create_server(sim: Simulator, secret_hex: str, port: int = 0) -> SimServer:
    return SimServer(sim, Gate(secret_hex), port)


class _Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server: SimServer

    def do_GET(self) -> None:
        self._answer("GET")

    def do_POST(self) -> None:
        self._answer("POST")

    def log_message(self, format: str, *args: object) -> None:
        return

    def _answer(self, method: str) -> None:
        headers: dict[str, str] = {}
        try:
            status, body, headers = self._run(method)
        except SimError as exc:
            status, body = exc.status, exc.body()
        except Exception as exc:  # 处理代码的缺陷：原因写到控制台，应答与真实桥相同
            self.log_error("%r", exc)
            print(f"模拟桥内部错误 {self.path}: {exc!r}", flush=True)
            status, body = 500, {"ok": False, "code": "internal", "message": "内部错误"}
        self._send(status, body, headers)

    def _run(self, method: str) -> tuple[int, dict, dict[str, str]]:
        raw = self._body()
        if method == "GET" and self.path == f"{PREFIX}/health":
            return 200, {**self.server.sim.health(), **self._auth(method, raw)}, {}
        self.server.gate.authorize(method, self.path, self.headers, raw)
        if method != "POST" or not self.path.startswith(PREFIX + "/"):
            raise missing("没有这个路由")
        return self.server.sim.handle(self.path, _parse(raw), self.server.gate.password)

    def _auth(self, method: str, raw: bytes) -> dict[str, bool]:
        # 与真实桥相同：健康检查带了签名头才检查并给出 auth，状态码不变。
        if not signed(self.headers):
            return {}
        try:
            self.server.gate.authorize(method, self.path, self.headers, raw)
        except SimError:
            return {"auth": False}
        return {"auth": True}

    def _body(self) -> bytes:
        length = self.headers.get("Content-Length") or "0"
        if not length.isdecimal() or int(length) > BODY_MAX:
            self.close_connection = True
            raise bad("请求体过长或长度无效")
        return self.rfile.read(int(length))

    def _send(self, status: int, body: dict, headers: dict[str, str]) -> None:
        raw = json.dumps(body, ensure_ascii=False, default=_number).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        for name, value in headers.items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(raw)


def _parse(raw: bytes) -> dict:
    try:
        body = json.loads(raw or b"{}", parse_float=Decimal, parse_constant=_not_a_number)
    except (ValueError, RecursionError) as exc:
        raise bad("请求体不是合法的 JSON") from exc
    if not isinstance(body, dict):
        raise bad("请求体必须是 JSON 对象")
    return body


def _not_a_number(text: str) -> None:
    raise ValueError(text)


def _number(value: object) -> float:
    if isinstance(value, Decimal):
        return float(value)
    raise TypeError(type(value).__name__)
