"""命令行：写命令的 --dry-run（预演）和 --idempotency-key（幂等键），名称解析 resolve，幂等结果查询 idem-get。
meta-fields、search、load-many、arc-get-many、voucher-view 在 u8co_cli_lookup，经这里并入。由 u8co_cli 并入。
调用统计 stats（u8co_cli_stats）、权限自检 perm-check（u8co_cli_perm_check）调 API 服务，不连桥，同样经这里登记。

resolve --item customer=张三贸易 --item inventory=示例存货X1 [--limit 5] [--include-disabled]
idem-get --route /u8co/v1/vouchers/verify --key <幂等键> [--caller <调用方>]
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_cli import _add_auth
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_cli_accounts import add_commands as add_accounts_commands
from co.client.u8co_cli_compat import HANDLERS as COMPAT_HANDLERS
from co.client.u8co_cli_compat import add_commands as add_compat_commands
from co.client.u8co_cli_lookup import HANDLERS as LOOKUP_HANDLERS
from co.client.u8co_cli_lookup import add_commands as add_lookup_commands
from co.client.u8co_cli_parity_profile import HANDLERS as PROFILE_HANDLERS
from co.client.u8co_cli_parity_profile import add_commands as add_profile_commands
from co.client.u8co_cli_perm_check import add_commands as add_perm_check_commands
from co.client.u8co_cli_stats import add_commands as add_stats_commands
from co.client.u8co_assist import bridge_route
from co.client.u8co_idem import add_key_arg
from co.client.u8co_gl_arc import GL_OPS

# 带 --dry-run 的写命令。旧路由 sale-order / dispatch 不支持预演（改用 verify）。
WRITE_COMMANDS = (
    "create", "update", "delete", "verify", "close", "generate", "lock",
    "wf-submit", "wf-withdraw", "wf-resubmit", "wf-approve", "wf-disagree", "wf-return", "wf-abandon",
    "gl-create", "gl-update", "arc-create", "arc-update", "arc-delete", "arc-customer-person",
    "arc-customer-fields", "arc-customer-address", "arc-customer-address-add", "arc-customer-address-delete",
    "arc-customer-invoice-company-add", "arc-customer-invoice-company-delete", "arc-customer-invoice-company",
    "arc-person-salesperson",  # 人员设置 / 取消业务员
    "arc-person-operator",  # 人员对应操作员
    "voucher-head-fix",  # 历史发货单表头修正
    "voucher-so-defines",  # 销售订单表头自定义项写入
    "voucher-tax-fix",  # 销售发票行税额拆分修正
    "voucher-change",  # 已审核单据变更
    "position-clear",  # 取消货位
    "openings-post", "periods-close",
    "ia-post", "ia-period-end", "openings-arap",
    "gl-reverse",  # 红字冲销
    "gl-copy",  # 复制凭证
    "gl-cash-flow",  # 现金流量录入
    "gl-transfer-pnl", "gl-transfer-custom",  # 期间损益结转、自定义转账（测试账套）
    "gl-transfer-fx",  # 汇兑损益结转（测试账套）
    "ia-voucher", "ia-voucher-delete",  # 存货核算制单、取消制单（测试账套）
    "ia-estimate-cost",  # 存货核算暂估成本录入（测试账套）
    "fa-change",  # 固定资产变动单新增
    "gl-compact", "gl-options",  # 凭证整理、总账选项修改（测试账套）
) + tuple(f"gl-{op}" for op in GL_OPS)
_DRY_HELP = "预演：桥照常校验（能回滚的操作真跑一遍再回滚），不写入；响应带 mode、docs、warnings"
_ITEM_HELP = "档案=名称或编码，例如 customer=张三贸易；可重复，最多 20 项"


# 幂等键在全部写命令上，含不支持预演的旧路由 sale-order / dispatch。
KEY_COMMANDS = WRITE_COMMANDS + ("sale-order", "dispatch")


def add_dry_flags(sub: Any) -> None:
    for name in WRITE_COMMANDS:
        cmd = sub.choices.get(name)
        if cmd is not None:
            cmd.add_argument("--dry-run", action="store_true", help=_DRY_HELP)
    for name in KEY_COMMANDS:
        cmd = sub.choices.get(name)
        # create、generate、gl-create、arc-create 早就有 --idempotency-key（传给库方法），不重复加。
        if cmd is not None and "--idempotency-key" not in cmd._option_string_actions:
            add_key_arg(cmd)


_ROUTE_HELP = "第一次请求的写路由，写成桥的路径 /u8co/v1/<路由>（/v1/<路由> 也认），如 /u8co/v1/vouchers/verify；读路由没有幂等键"


def _route_arg(text: str) -> str:
    """--route 的取值：桥的写路由，/u8co/v1/... 或 /v1/... 都认。"""
    try:
        bridge_route(text)
    except ValueError as exc:
        raise argparse.ArgumentTypeError(str(exc)) from None
    return text


def add_commands(sub: Any) -> None:
    resolve = sub.add_parser("resolve")
    _add_auth(resolve)
    resolve.add_argument("--item", required=True, action="append", metavar="ARCHIVE=Q", help=_ITEM_HELP)
    resolve.add_argument("--limit", type=int)
    resolve.add_argument("--include-disabled", action="store_true")
    idem = sub.add_parser("idem-get")
    _add_auth(idem)
    idem.add_argument("--route", required=True, type=_route_arg, metavar="ROUTE", help=_ROUTE_HELP)
    idem.add_argument("--key", required=True)
    idem.add_argument("--caller")
    add_lookup_commands(sub)
    add_profile_commands(sub)
    add_compat_commands(sub)
    add_stats_commands(sub)
    add_perm_check_commands(sub)
    add_accounts_commands(sub)


def parse_items(values: list[str]) -> list[dict[str, str]]:
    items = []
    for text in values:
        archive, sep, query = text.partition("=")
        if not sep or not archive.strip() or not query.strip():
            raise SystemExit("--item 要写成 ARCHIVE=Q，例如 customer=张三贸易")
        items.append({"archive": archive.strip(), "q": query.strip()})
    return items


def dry_client(client: U8CoClient, parsed: argparse.Namespace) -> U8CoClient:
    """带 --dry-run 时换成预演客户端，带 --idempotency-key 时换成带键的客户端；预演不能带幂等键。"""
    key = getattr(parsed, "idempotency_key", None)
    if not getattr(parsed, "dry_run", False):
        return client if key is None else client.keyed(key)
    if key is not None:
        raise SystemExit("预演不能带 --idempotency-key")
    return client.dry()


def _cmd_resolve(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.resolve(call, parse_items(parsed.item), parsed.limit, parsed.include_disabled)


def _cmd_idem(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    return client.idempotency_get(call, parsed.route, parsed.key, parsed.caller)


HANDLERS = {"resolve": _cmd_resolve, "idem-get": _cmd_idem, **LOOKUP_HANDLERS, **PROFILE_HANDLERS, **COMPAT_HANDLERS}
