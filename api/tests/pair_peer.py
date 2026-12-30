"""测试用配对服务：实现配对协议（u8co_api/pairing.py），供单元测试与安装端到端测试调用。

命令行用法：
  python api/tests/pair_peer.py --port P --code C --bridge-url U --secret-file F --accounts 801 [--once]
"""

from __future__ import annotations

import argparse
import email.utils
import hmac
import json
import re
import sys
import threading
import time
from dataclasses import dataclass
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

_API_ROOT = str(Path(__file__).resolve().parents[1])
if _API_ROOT not in sys.path:
    sys.path.insert(0, _API_ROOT)

from u8co_api import connect_file, pairing  # noqa: E402 -- 脚本直接运行时需先加入 api/ 搜索路径

_MAX_BODY = 1024
_HEX64 = re.compile(r"^[0-9a-f]{64}\Z")


@dataclass
class PeerConfig:
    code: str
    bridge_url: str
    secret: str
    accounts: tuple[str, ...]
    read_only: tuple[str, ...] = ()
    client_address: str = ""
    once: bool = False
    skew: int = 0


class PairServer:
    """线程化配对测试服务端；once=True 时在首次完整返回 200 后自动停止。"""

    def __init__(self, config: PeerConfig, host: str = "127.0.0.1", port: int = 0) -> None:
        self.config = config
        self.normalized_code = pairing.normalize_code(config.code)
        self.expected_proof = pairing.claim_proof(self.normalized_code)
        self.claims = 0
        self.raw_override: bytes | None = None
        self._server = ThreadingHTTPServer((host, port), type("Handler", (_Handler,), {"peer": self}))
        self._thread = threading.Thread(target=self._server.serve_forever, args=(0.05,), daemon=True)

    @property
    def port(self) -> int:
        return int(self._server.server_address[1])

    @property
    def address(self) -> str:
        host = str(self._server.server_address[0])
        return f"{pairing.format_host(host)}:{self.port}"

    def start(self) -> None:
        self._thread.start()

    def serve_forever(self) -> None:
        self._server.serve_forever(poll_interval=0.05)

    def close(self) -> None:
        self._server.shutdown()
        self._server.server_close()

    def document_bytes(self) -> bytes:
        if self.raw_override is not None:
            return self.raw_override
        conn = connect_file.Connection(
            self.config.bridge_url,
            self.config.secret,
            self.config.accounts,
            self.config.read_only,
        )
        return connect_file.dumps(conn, self.normalized_code)


def _error_body(code: str, message: str) -> bytes:
    return json.dumps({"error": {"code": code, "message": message}}, ensure_ascii=False).encode("utf-8")


def _parse_claim(raw: bytes) -> tuple[str | None, str]:
    try:
        doc = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        return None, "请求体不是有效 JSON"
    if not isinstance(doc, dict) or doc.get("version") != pairing.PROTOCOL_VERSION:
        return None, "请求版本无效"
    proof = doc.get("proof")
    if not isinstance(proof, str) or _HEX64.fullmatch(proof) is None:
        return None, "proof 格式无效"
    return proof, ""


class _Handler(BaseHTTPRequestHandler):
    peer: PairServer

    def log_message(self, *args) -> None:
        pass

    def date_time_string(self, timestamp=None) -> str:
        return email.utils.formatdate(time.time() + self.peer.config.skew, usegmt=True)

    def _send(self, status: int, body: bytes) -> bool:
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
            self.wfile.flush()
            return True
        except OSError:
            return False

    def do_POST(self) -> None:
        if self.path != pairing.CLAIM_PATH:
            self._send(404, _error_body("not_found", "配对未开启"))
            return
        if self.peer.config.client_address and self.client_address[0] != self.peer.config.client_address:
            self._send(403, _error_body("wrong_address", "来源地址不匹配"))
            return
        raw = self._read_body()
        if raw is None:
            self._send(400, _error_body("invalid", "请求体超过限制"))
            return
        proof, problem = _parse_claim(raw)
        if proof is None:
            self._send(400, _error_body("invalid", problem))
            return
        if not hmac.compare_digest(proof, self.peer.expected_proof):
            self._send(403, _error_body("wrong_code", "配对码不正确"))
            return
        self.peer.claims += 1
        if self._send(200, self.peer.document_bytes()) and self.peer.config.once:
            threading.Thread(target=self.peer.close, daemon=True).start()

    def _read_body(self) -> bytes | None:
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            return None
        if length < 0 or length > _MAX_BODY:
            return None
        return self.rfile.read(length)


def _parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="配对协议测试服务端")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--code", required=True)
    parser.add_argument("--bridge-url", required=True)
    parser.add_argument("--secret-file", required=True)
    parser.add_argument("--accounts", required=True)
    parser.add_argument("--readonly-accounts", default="")
    parser.add_argument("--client-address", default="")
    parser.add_argument("--skew", type=int, default=0)
    parser.add_argument("--once", action="store_true")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = _parse_args(argv)
    secret = Path(args.secret_file).read_text(encoding="ascii").strip()
    accounts = tuple(item.strip() for item in args.accounts.split(",") if item.strip())
    read_only = tuple(item.strip() for item in args.readonly_accounts.split(",") if item.strip())
    config = PeerConfig(
        code=args.code,
        bridge_url=args.bridge_url,
        secret=secret,
        accounts=accounts,
        read_only=read_only,
        client_address=args.client_address,
        once=args.once,
        skew=args.skew,
    )
    server = PairServer(config, host=args.host, port=args.port)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
