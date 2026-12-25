"""命令行：U8 兼容性自检 compat status、compat check。由 u8co_cli_assist 并入。

compat status [--detail]：最近一次自检的结果（summary、recorded、各范围与账套库的状态和差异），不要账套和口令
compat check --acc 801 --year 2026 --operator op001 --date 2026-09-27：立即自检，登录一次（须是账套主管）
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _BASE_HELP, _add_auth
from co.client.u8co_client import U8Call, U8CoClient


def add_commands(sub: Any) -> None:
    compat = sub.add_parser("compat")
    inner = compat.add_subparsers(dest="compat_command", required=True)
    status = inner.add_parser("status")
    status.add_argument("--base-url", default=None, help=_BASE_HELP)
    status.add_argument("--detail", action="store_true", help="另给各范围当前的完整清单")
    check = inner.add_parser("check")
    _add_auth(check)


def _cmd_check(client: U8CoClient, call: U8Call, _parsed: argparse.Namespace) -> dict[str, Any]:
    return client.compat_check(call)


HANDLERS = {"compat": _cmd_check}
