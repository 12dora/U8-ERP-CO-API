"""命令 u8co-api stats：本机查看谁在调用、用了哪些接口、最近哪些调用失败。

只读统计库和审计文件，不走 HTTP，不要令牌。--json 输出一行纯 ASCII 的 JSON，供管理工具解析。
退出码：0 成功，1 失败，2 用法不对。
"""

from __future__ import annotations

import argparse
import os
from collections.abc import Callable
from datetime import datetime, timezone

from u8co_api import cli_common, co_stats_recent, co_stats_report
from u8co_api.caller_keys_file import KeyFileError
from u8co_api.caller_keys_store import load_document
from u8co_api.cli_common import Parser
from u8co_api.co_stats_report import ENABLE_HINT, Identities, Source, Window
from u8co_api.trust import load_trust

DEFAULT_DAYS = 7
DEFAULT_LIMIT = 50


def utc_now() -> datetime:
    return datetime.now(timezone.utc)


def _positive(top: int) -> Callable[[str], int]:
    def convert(raw: str) -> int:
        value = int(raw) if raw.isascii() and raw.isdigit() else 0
        if not 1 <= value <= top:
            raise argparse.ArgumentTypeError(f"必须是 1 到 {top} 的整数")
        return value

    return convert


def build_parser() -> argparse.ArgumentParser:
    common = Parser(add_help=False)
    common.add_argument("--days", type=_positive(3660), default=DEFAULT_DAYS, help="最近几天，缺省 7")
    common.add_argument("--caller", help="只看这个调用方（密钥名称或信任项名称）")
    common.add_argument("--json", action="store_true", help="输出一行 JSON")
    parser = Parser(prog="u8co-api stats", description="本机查看调用记录", allow_abbrev=False)
    commands = parser.add_subparsers(dest="command", required=True, metavar="命令")
    for name, text in (("callers", "按调用方汇总"), ("usage", "按接口汇总"), ("recent", "最近失败的调用")):
        found = commands.add_parser(name, parents=[common], help=text, description=text, allow_abbrev=False)
        if name == "recent":
            found.add_argument("--limit", type=_positive(1000), default=DEFAULT_LIMIT, help="最多几条，缺省 50")
    return parser


def identities() -> Identities:
    """读不到密钥文件或信任配置时照常给结果，类别按调用方的写法判断。"""
    trust: frozenset[str] = frozenset()
    keys: dict[str, str] = {}
    try:
        trust = frozenset(item.name for item in load_trust(os.environ))
    except SystemExit:
        pass
    path = os.environ.get("U8CO_KEYS_FILE", "").strip()
    if path:
        try:
            keys = {row["id"]: row["name"] for row in load_document(path)["keys"]}
        except KeyFileError:
            pass
    return Identities(trust, keys)


def _source(args: argparse.Namespace) -> Source:
    from u8co_api.co_routes import route_catalog

    store = None
    # recent 只读审计文件，统计库的配置写错也要能查。
    if args.command != "recent":
        store = co_stats_report.open_stats(os.environ)
        if store is None:
            raise KeyFileError(ENABLE_HINT, "stats_not_configured")
    return Source(store, route_catalog(), identities(), args.caller)


def run(args: argparse.Namespace) -> dict:
    source = _source(args)
    window = Window(args.days, utc_now())
    if args.command == "recent":
        directory = os.environ.get("U8CO_AUDIT_DIR", "").strip()
        return co_stats_recent.failures(directory, source, window, args.limit)
    return getattr(co_stats_report, args.command)(source, window)


def render(command: str, result: dict) -> str:
    rows = result["failures" if command == "recent" else "operations" if command == "usage" else "callers"]
    lines = [f"{result['from']} 到 {result['to']}（UTC）"]
    if command == "callers":
        lines += [
            f"{row['name'] or '（未认证）'}  {row['kind']}  调用 {row['calls']}  写入 {row['writes']}  "
            f"失败 {row['failures']}  最后 {row['last_call_at']}"
            for row in rows
        ]
    elif command == "usage":
        lines += [f"{row['title']}  {row['endpoint']}  调用 {row['calls']}  失败 {row['failures']}" for row in rows]
    else:
        lines += [
            f"{row['time']}  {row['caller'] or '（未认证）'}  {row['title'] or ''}  {','.join(row['operators'])}  "
            f"{row['status']} {row['code']}  {row['message']}"
            for row in rows
        ]
    return "\n".join(lines if rows else [*lines, "没有记录。"])


def _execute(argv: list[str]) -> tuple[argparse.Namespace, dict]:
    args = build_parser().parse_args(argv)
    args.warnings = []
    return args, run(args)


def main(argv: list[str]) -> int:
    return cli_common.run(argv, _execute, render)
