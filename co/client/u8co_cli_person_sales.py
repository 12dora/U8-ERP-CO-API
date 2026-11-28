"""人员设置 / 取消业务员命令：arc-person-salesperson --code P900011 --salesperson true|false
[--dept D901] [--valid-date 2026-10-20] [--expect true|false]。dept、valid-date 只在设为业务员时给。由 u8co_cli_gl_arc 并入。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_arc_person_sales import PersonSalesperson
from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient

COMMAND = "arc-person-salesperson"
_BOOL = ("true", "false")


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser(COMMAND)
    _add_auth(cmd)
    cmd.add_argument("--code", required=True)
    cmd.add_argument("--salesperson", required=True, choices=_BOOL, help="true 设为业务员，false 取消")
    cmd.add_argument("--dept", default=None, help="业务部门；缺省取人员档案的部门（只在设为业务员时）")
    cmd.add_argument("--valid-date", default=None, help="业务员有效日期 yyyy-MM-dd（只在设为业务员时）")
    cmd.add_argument("--expect", default=None, choices=_BOOL, help="调用方认为的当前是否业务员")


def _cmd(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    expect = None if parsed.expect is None else parsed.expect == "true"
    ask = PersonSalesperson(parsed.code, parsed.salesperson == "true", parsed.dept, parsed.valid_date, expect)
    return client.arc_person_salesperson(call, ask)


HANDLERS = {COMMAND: _cmd}
