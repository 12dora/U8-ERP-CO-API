"""取消货位命令：position-clear --type other_out --id N [--line-id M]。--dry-run、--idempotency-key 由 u8co_cli_assist 加。
由 u8co_cli_gl_arc 并入。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_position_clear import POSITION_CLEAR_KINDS


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser("position-clear")
    _add_auth(cmd)
    cmd.add_argument("--type", required=True, choices=POSITION_CLEAR_KINDS)
    cmd.add_argument("--id", required=True, type=int)
    cmd.add_argument("--line-id", default=None, type=int)


def _cmd_position_clear(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.position_clear(call, parsed.type, parsed.line_id)


HANDLERS = {"position-clear": _cmd_position_clear}
