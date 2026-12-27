"""setup 用例共用的假桥：健康检查、账套清单和登录检查，按 co_crypto 验签名。"""

from __future__ import annotations

import email.utils
import hmac
import json
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from u8co_api.co_crypto import SignedRequest, derive_keys, sign

SECRET = "0123456789abcdef" * 4


class FakeBridge:
    def __init__(self, accounts=("801", "802"), read_only=(), skew: int = 0, secret: str = SECRET) -> None:
        self.accounts, self.read_only, self.skew, self.secret = accounts, read_only, skew, secret
        self.names: dict[str, str] = {}
        self.logins: list[dict] = []
        self.login_ok = True
        # 账套清单的 503 说明；空串为正常。
        self.failure = ""
        self.failure_detail: dict | None = None
        self.health = {"ok": True, "version": "1"}
        self._server = ThreadingHTTPServer(("127.0.0.1", 0), _handler(self))
        threading.Thread(target=self._server.serve_forever, args=(0.05,), daemon=True).start()

    @property
    def url(self) -> str:
        return f"http://127.0.0.1:{self._server.server_address[1]}/u8co"

    def close(self) -> None:
        self._server.shutdown()
        self._server.server_close()

    def answer(self, path: str, body: dict) -> tuple[int, dict]:
        if path == "/u8co/v1/meta":
            return 200, {"ok": True}
        if path == "/u8co/v1/meta/accounts" and self.failure:
            reply: dict = {"ok": False, "code": "unavailable", "message": self.failure}
            if self.failure_detail is not None:
                reply["detail"] = self.failure_detail
            return 503, reply
        if path == "/u8co/v1/meta/accounts":
            rows = [
                {"acc": a, "name": self.names.get(a, ""), "read_only": a in self.read_only}
                for a in body["accounts"]
                if a in self.accounts
            ]
            return 200, {"ok": True, "accounts": rows}
        if path == "/u8co/v1/login-check":
            self.logins.append(body)
            if self.login_ok:
                return 200, {"ok": True}
            return 422, {"ok": False, "code": "login_failed", "message": "口令不正确"}
        return 404, {"ok": False, "code": "not_found", "message": "未知路径"}


def _handler(bridge: FakeBridge):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args) -> None:
            pass

        def date_time_string(self, timestamp=None) -> str:
            return email.utils.formatdate(time.time() + bridge.skew, usegmt=True)

        def _send(self, status: int, body: dict) -> None:
            data = json.dumps(body).encode()
            self.send_response(status)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def do_GET(self) -> None:
            self._send(200, bridge.health)

        def do_POST(self) -> None:
            raw = self.rfile.read(int(self.headers["Content-Length"]))
            signed = SignedRequest("POST", self.path, raw, self.headers["X-U8co-Ts"], self.headers["X-U8co-Nonce"])
            expected = sign(derive_keys(bridge.secret)[0], signed)
            if not hmac.compare_digest(expected, self.headers["X-U8co-Sig"]):
                self._send(401, {"ok": False, "code": "unauthorized", "message": ""})
                return
            self._send(*bridge.answer(self.path, json.loads(raw)))

    return Handler
