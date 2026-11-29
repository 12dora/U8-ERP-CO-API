"""存货核算暂估成本录入命令（测试账套）：
ia-estimate-cost --line LINE=COST[:AMOUNT] ... [--expect LINE=COST:AMOUNT | LINE=] ...

LINE 是采购入库单行 ID（RdRecords01.AutoID），COST 是不含税单价，AMOUNT 是不含税金额（省略按单价 × 数量取整）。
--expect 是改前的值（LINE= 表示当前为空）。由 u8co_cli_gl_arc 并入。--dry-run、--idempotency-key 由 u8co_cli_assist.add_dry_flags 统一加。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_ia_estimate import IaEstimateLine

COMMAND = "ia-estimate-cost"


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser(COMMAND)
    _add_auth(cmd)
    cmd.add_argument("--line", action="append", default=[], metavar="LINE=COST[:AMOUNT]", help="入库单行和不含税单价、金额，可重复")
    cmd.add_argument("--expect", action="append", default=[], metavar="LINE=COST:AMOUNT", help="改前的值（LINE= 表示当前为空），可重复")


def _row(text: str, option: str) -> IaEstimateLine:
    head, sep, tail = text.partition("=")
    if not sep or not head.isdigit():
        raise SystemExit(f"{option} 必须是 LINE=COST[:AMOUNT]，如 1001=7.5:600（收到 {text}）")
    cost, _, amount = tail.partition(":")
    return IaEstimateLine(int(head), cost or None, amount or None)


def _cmd(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    lines = tuple(_row(text, "--line") for text in parsed.line)
    expect = tuple(_row(text, "--expect") for text in parsed.expect)
    return client.ia_estimate_cost(call, lines, expect)


HANDLERS = {COMMAND: _cmd}
