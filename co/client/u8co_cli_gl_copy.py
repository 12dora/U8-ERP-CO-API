"""总账复制凭证命令：gl-copy --period P --sign S --no N [--voucher-date yyyy-MM-dd] [--sign-to S] [--copies N]。

由 u8co_cli_gl_arc 并入。--dry-run、--idempotency-key 由 u8co_cli_assist.add_dry_flags 统一加（命令在 WRITE_COMMANDS 里）。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_gl_copy import GlCopyAsk
from co.client.u8co_gl_arc import GlKey

COPY_COMMAND = "gl-copy"


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser(COPY_COMMAND)
    _add_auth(cmd)
    cmd.add_argument("--period", required=True, type=int, help="源凭证的会计期间")
    cmd.add_argument("--sign", required=True, help="源凭证的类别字")
    cmd.add_argument("--no", required=True, type=int, help="源凭证号")
    cmd.add_argument("--voucher-date", help="新凭证日期 yyyy-MM-dd，缺省取源凭证日期")
    cmd.add_argument("--sign-to", help="新凭证的类别字，缺省同源凭证")
    cmd.add_argument("--copies", type=int, default=1, help="复制份数 1 到 20，缺省 1")


def _cmd_copy(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    ask = GlCopyAsk(GlKey(parsed.period, parsed.sign, parsed.no), parsed.voucher_date, parsed.sign_to, parsed.copies)
    return client.gl_copy(call, ask)


HANDLERS = {COPY_COMMAND: _cmd_copy}
