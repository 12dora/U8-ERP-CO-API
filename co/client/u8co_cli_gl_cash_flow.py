"""总账现金流量录入命令：gl-cash-flow --period P --sign S --no N (--file lines.json | --clear)。

--file 是 {"lines": [{"entry": 1, "cash_flow": [{"item": "07", "credit": 100}]}]}；--clear 清空整张凭证的现金流量。
由 u8co_cli_gl_arc 并入。--dry-run、--idempotency-key 由 u8co_cli_assist.add_dry_flags 统一加（命令在 WRITE_COMMANDS 里）。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth, _json_object
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_gl_arc import GlKey
from co.client.u8co_gl_cash_flow import GlCashFlowAsk

CASH_FLOW_COMMAND = "gl-cash-flow"


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser(CASH_FLOW_COMMAND)
    _add_auth(cmd)
    cmd.add_argument("--period", required=True, type=int, help="凭证的会计期间")
    cmd.add_argument("--sign", required=True, help="凭证类别字")
    cmd.add_argument("--no", required=True, type=int, help="凭证号")
    source = cmd.add_mutually_exclusive_group(required=True)
    source.add_argument("--file", help='JSON 文件：{"lines": [{"entry": 行号, "cash_flow": [...]}]}')
    source.add_argument("--clear", action="store_true", help="清空整张凭证的现金流量")


def _lines(parsed: argparse.Namespace) -> list[dict[str, Any]]:
    if parsed.clear:
        return []
    data = _json_object(parsed.file)
    if set(data) != {"lines"} or not isinstance(data["lines"], list):
        raise SystemExit("现金流量文件只能包含 lines 数组")
    return data["lines"]


def _cmd_cash_flow(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    ask = GlCashFlowAsk(GlKey(parsed.period, parsed.sign, parsed.no), _lines(parsed))
    return client.gl_cash_flow(call, ask)


HANDLERS = {CASH_FLOW_COMMAND: _cmd_cash_flow}
