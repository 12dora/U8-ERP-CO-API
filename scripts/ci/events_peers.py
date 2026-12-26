"""CI 用：事件服务的两个对端——模拟桥（co/simbridge）和推送接收端，都只监听本机。

接收端核对签名后把每个事件的「类型 变化」追加到 --out 文件；签名不对回 401。
"""

from __future__ import annotations

import argparse
import json
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))

from co.simbridge.app import Simulator  # noqa: E402  先把仓库根加进模块路径
from co.simbridge.server import create_server  # noqa: E402  同上
from u8co_events.http_push import load_key, sign  # noqa: E402  同上


def receiver(port: int, key: bytes, out: Path) -> ThreadingHTTPServer:
    class Handler(BaseHTTPRequestHandler):
        def do_POST(self) -> None:  # noqa: N802  http.server 约定的方法名
            body = self.rfile.read(int(self.headers["Content-Length"]))
            want = sign(key, self.headers["webhook-id"], self.headers["webhook-timestamp"], body)
            good = self.headers["webhook-signature"] == want
            if good:
                event = json.loads(body)
                with out.open("a", encoding="utf-8") as handle:
                    handle.write(f"{event['type']} {event['kind']}\n")
            self.send_response(204 if good else 401)
            self.end_headers()

    return ThreadingHTTPServer(("127.0.0.1", port), Handler)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--bridge-port", type=int, required=True)
    parser.add_argument("--bridge-secret-file", required=True)
    parser.add_argument("--push-port", type=int, required=True)
    parser.add_argument("--push-secret-file", required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    secret = Path(args.bridge_secret_file).read_text(encoding="ascii").strip()
    bridge = create_server(Simulator(), secret, args.bridge_port)
    threading.Thread(target=bridge.serve_forever, daemon=True).start()
    receiver(args.push_port, load_key(args.push_secret_file), args.out).serve_forever()


if __name__ == "__main__":
    main()
