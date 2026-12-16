"""已审核单据变更命令：voucher-change --type dispatch|sale_order|purchase_order|arrival --id N --file change.json [--reason 文本]。
change.json 同 update：只含 head、lines。--reason 只有发货单可用。--dry-run、--idempotency-key 由 u8co_cli_assist 统一加。
由 u8co_cli_gl_arc 并入。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_change import CHANGE_KINDS, VoucherChange
from co.client.u8co_cli import _add_auth, _head_lines
from co.client.u8co_client import U8Call, U8CoClient


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser("voucher-change")
    _add_auth(cmd)
    cmd.add_argument("--type", required=True, choices=CHANGE_KINDS)
    cmd.add_argument("--id", required=True, type=int)
    cmd.add_argument("--file", required=True)
    cmd.add_argument("--reason", default=None)


def _change_from(parsed: argparse.Namespace) -> VoucherChange:
    data = _head_lines(parsed.file)
    if "head" not in data and "lines" not in data:
        raise SystemExit("单据文件要包含 head 或 lines")
    return VoucherChange(parsed.type, data.get("head"), data.get("lines"), parsed.reason)


def _cmd_change(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.voucher_change(call, _change_from(parsed))


HANDLERS = {"voucher-change": _cmd_change}
