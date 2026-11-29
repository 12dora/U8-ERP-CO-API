"""人员对应操作员命令：arc-person-operator --person P900011 --user op002 --action link|unlink。
--user 是被对应的操作员（--operator 是登录用的操作员）。由 u8co_cli_gl_arc 并入。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_arc_person_operator import PersonOperator
from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient

COMMAND = "arc-person-operator"


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser(COMMAND)
    _add_auth(cmd)
    cmd.add_argument("--person", required=True, help="人员编码")
    cmd.add_argument("--user", required=True, help="被对应的操作员编码（不是登录用的 --operator）")
    cmd.add_argument("--action", required=True, choices=("link", "unlink"), help="link 建立对应，unlink 解除")


def _cmd(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.arc_person_operator(call, PersonOperator(parsed.person, parsed.user, parsed.action == "link"))


HANDLERS = {COMMAND: _cmd}
