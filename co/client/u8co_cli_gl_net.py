"""凭证整理与总账选项修改命令（测试账套）：
gl-compact --period P [--fiscal-year Y] [--order number|date|audit]
gl-options --set NAME=VALUE ...（VALUE 原样按字符串发送，桥按选项类型校验：布尔写 True / False，整数写数字）
  | --file items.json（{"items": {选项名: 值}}，值保留 JSON 类型）

由 u8co_cli_gl_arc 并入。--dry-run、--idempotency-key 由 u8co_cli_assist.add_dry_flags 统一加（命令在 WRITE_COMMANDS 里）。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth, _json_object
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_gl_net import COMPACT_ORDERS, GlCompactAsk

COMPACT_COMMAND = "gl-compact"
OPTIONS_COMMAND = "gl-options"


def add_commands(sub: Any) -> None:
    compact = sub.add_parser(COMPACT_COMMAND)
    _add_auth(compact)
    compact.add_argument("--period", required=True, type=int, help="会计期间 1 到 12")
    compact.add_argument("--fiscal-year", type=int, help="会计年度，缺省取登录日期的年份")
    compact.add_argument("--order", choices=COMPACT_ORDERS, default="number", help="排序：凭证号、制单日期、审核日期")
    options = sub.add_parser(OPTIONS_COMMAND)
    _add_auth(options)
    source = options.add_mutually_exclusive_group(required=True)
    source.add_argument("--set", action="append", metavar="NAME=VALUE", help="一个选项；可重复，最多 30 项")
    source.add_argument("--file", help='JSON 文件：{"items": {选项名: 值}}')


def _items(parsed: argparse.Namespace) -> dict[str, Any]:
    if parsed.file:
        data = _json_object(parsed.file)
        if set(data) != {"items"} or not isinstance(data["items"], dict):
            raise SystemExit("选项文件只能包含 items 对象")
        return data["items"]
    items: dict[str, Any] = {}
    for pair in parsed.set:
        name, sep, value = pair.partition("=")
        if not sep or not name:
            raise SystemExit(f"--set 必须写成 NAME=VALUE：{pair}")
        if name.lower() in {key.lower() for key in items}:
            raise SystemExit(f"--set 的选项 {name} 重复（不区分大小写）")
        items[name] = value
    return items


def _cmd_compact(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.gl_compact(call, GlCompactAsk(parsed.period, parsed.fiscal_year, parsed.order))


def _cmd_options(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.gl_options(call, _items(parsed))


HANDLERS = {COMPACT_COMMAND: _cmd_compact, OPTIONS_COMMAND: _cmd_options}
