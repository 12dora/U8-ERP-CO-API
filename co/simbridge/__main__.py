"""python -m co.simbridge --port 端口 --secret-file 文件"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

from co.simbridge.app import Simulator
from co.simbridge.server import HOST, create_server

NOTICE = """\
模拟桥（不是 U8）  http://{host}:{port}/u8co
  账套 {accounts}，操作员 {operators}，口令 {password}；数据只在内存中，重启后复原。
  不计算价税、成本和库存，不检查权限、期间和审批；这里通过不代表在 U8 上可行。
  支持范围以外的路由返回 501 not_simulated。"""


def main(argv: list[str] | None = None) -> int:
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(errors="backslashreplace")
    parser = argparse.ArgumentParser(prog="python -m co.simbridge", description="模拟桥：只监听本机，数据在内存中")
    parser.add_argument("--port", type=int, default=18090, help="监听端口，缺省 18090")
    parser.add_argument("--secret-file", required=True, help="共享密钥文件：一行 64 位小写十六进制")
    args = parser.parse_args(argv)
    sim = Simulator()
    try:
        secret = Path(args.secret_file).read_text(encoding="ascii").strip()
        server = create_server(sim, secret, args.port)
    except (OSError, ValueError) as exc:
        print(f"模拟桥没有启动：{exc}", file=sys.stderr)
        return 1
    print(NOTICE.format(host=HOST, port=server.server_port, **sim.summary()), flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
