"""序列号命令：stock-serials、stock-serial-history。由 u8co_cli_gl_arc 并入。"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_stock import StockSerialHistoryQuery, StockSerialsQuery


def add_commands(sub: Any) -> None:
    serials = sub.add_parser("stock-serials")
    _add_auth(serials)
    for flag in ("--sn", "--sn-prefix", "--inv", "--wh", "--position", "--batch"):
        serials.add_argument(flag, default="")
    for flag in ("--state", "--after", "--limit"):
        serials.add_argument(flag, type=int)
    history = sub.add_parser("stock-serial-history")
    _add_auth(history)
    history.add_argument("--sn", required=True)
    history.add_argument("--inv", default="")
    history.add_argument("--after", default="")
    history.add_argument("--limit", type=int)


def _cmd_serials(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    query = StockSerialsQuery(
        sn=parsed.sn,
        sn_prefix=parsed.sn_prefix,
        inv=parsed.inv,
        wh=parsed.wh,
        position=parsed.position,
        batch=parsed.batch,
        state=parsed.state,
        after=parsed.after,
        limit=parsed.limit,
    )
    return client.stock_serials(call, query)


def _cmd_history(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    query = StockSerialHistoryQuery(sn=parsed.sn, inv=parsed.inv, after=parsed.after, limit=parsed.limit)
    return client.stock_serial_history(call, query)


HANDLERS = {"stock-serials": _cmd_serials, "stock-serial-history": _cmd_history}
