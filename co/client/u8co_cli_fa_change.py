"""固定资产变动单命令：
fa-change (--card 00001 | --asset-no A900001) --change-type 1 --value 0.01 --reason 原因 [--site-after 地点]
[--handler op001] [--currency USD --exchange-rate 6.5]
--value 随 --change-type：1 原值增加、2 原值减少、11 计提减值准备为变动金额；4 使用状况、7 折旧方法、10 类别为变动后的编码；
5 累计折旧为变动后的累计折旧；6 使用年限为变动后的月数；9 净残值为变动后的净残值金额。3、8、12、13 桥回 409。

由 u8co_cli_gl_arc 并入。--dry-run、--idempotency-key 由 u8co_cli_assist.add_dry_flags 统一加（命令在 WRITE_COMMANDS 里）。
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_fa_change import FaChangeAsk

COMMAND = "fa-change"


def add_commands(sub: Any) -> None:
    cmd = sub.add_parser(COMMAND)
    _add_auth(cmd)
    cmd.add_argument("--card", help="卡片编号；与 --asset-no 二选一")
    cmd.add_argument("--asset-no", help="资产编号；与 --card 二选一")
    cmd.add_argument(
        "--change-type",
        required=True,
        type=int,
        help="变动类型：1 原值增加、2 原值减少、4 使用状况、5 累计折旧、6 使用年限、7 折旧方法、9 净残值、10 类别、"
        "11 计提减值准备（其余 409）",
    )
    cmd.add_argument(
        "--value",
        help="变动内容：1/2/11 金额（大于 0）；4/7/10 变动后的编码；5 变动后的累计折旧；6 变动后的月数（1-999）；"
        "9 变动后的净残值金额。金额最多 2 位小数",
    )
    cmd.add_argument("--reason", required=True, help="变动原因")
    cmd.add_argument("--site-after", help="变动后存放地点")
    cmd.add_argument("--handler", help="经手人，缺省登录操作员")
    cmd.add_argument("--currency", help="币种名称，缺省本位币")
    cmd.add_argument("--exchange-rate", help="汇率，缺省 1；要同时给 --currency")


def _ask(parsed: argparse.Namespace) -> FaChangeAsk:
    return FaChangeAsk(
        change_type=parsed.change_type,
        reason=parsed.reason,
        card=parsed.card or "",
        asset_no=parsed.asset_no or "",
        value=parsed.value or "",
        site_after=parsed.site_after or "",
        handler=parsed.handler or "",
        currency=parsed.currency or "",
        exchange_rate=parsed.exchange_rate,
    )


def _cmd(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.fa_change_create(call, _ask(parsed))


HANDLERS = {COMMAND: _cmd}
