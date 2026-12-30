"""安装端到端测试的 U8 连接服务替身：健康检查、账套、登录核对，并把授权码领取请求转给 pair_peer.py。

用法：python scripts/ci/pair_front.py <监听地址> <端口> <pair_peer 端口> <连接密钥文件>（PYTHONPATH 含 api/）
"""

from __future__ import annotations

import hmac
import http.client
import json
import pathlib
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from u8co_api.co_crypto import SignedRequest, derive_keys, sign

host, fport, pport, sec_path = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), pathlib.Path(sys.argv[4])
JSON_TYPE = "application/json; charset=utf-8"


class Mux(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def _send(self, code, data, ctype="application/json; charset=utf-8"):
        self.send_response(code); self.send_header("Content-Type", ctype); self.send_header("Content-Length", str(len(data)))
        self.end_headers(); self.wfile.write(data)
    def _proxy_pair(self):
        body = self.rfile.read(int(self.headers.get("Content-Length") or "0"))
        hdrs = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "connection")}
        conn = http.client.HTTPConnection("127.0.0.1", pport, timeout=30)
        try:
            conn.request(self.command, self.path, body=body, headers=hdrs)
            resp = conn.getresponse(); data = resp.read()
            self._send(resp.status, data, resp.getheader("Content-Type") or "application/json")
        finally: conn.close()
    def do_GET(self):
        if self.path == "/u8co/v1/health": self._send(200, b'{"ok":true,"version":"1"}')
        else: self._send(404, b'{"ok":false}')
    def do_POST(self):
        if self.path.startswith("/u8co-pair/"): return self._proxy_pair()
        raw = self.rfile.read(int(self.headers.get("Content-Length") or "0"))
        sec = sec_path.read_text(encoding="ascii").strip()
        req = SignedRequest("POST", self.path, raw, self.headers.get("X-U8co-Ts", ""), self.headers.get("X-U8co-Nonce", ""))
        if not hmac.compare_digest(sign(derive_keys(sec)[0], req), self.headers.get("X-U8co-Sig", "")):
            return self._send(401, b'{"ok":false,"code":"unauthorized","message":"bad sig"}')
        doc = json.loads(raw or b"{}")
        if self.path == "/u8co/v1/meta/accounts":
            rows = [{"acc": a, "name": f"A{a}", "read_only": False} for a in doc.get("accounts", []) if a in ("801", "802")]
            return self._send(200, json.dumps({"ok": True, "accounts": rows}).encode())
        if self.path == "/u8co/v1/login-check":
            ok = doc.get("acc") == "801" and doc.get("operator") == "op001" and bool(doc.get("password") or doc.get("password_enc"))
            return self._send(200 if ok else 422, json.dumps({"ok": ok, "message": "" if ok else "bad"}).encode())
        self._send(200, b'{"ok":true}')
ThreadingHTTPServer((host, fport), Mux).serve_forever()
