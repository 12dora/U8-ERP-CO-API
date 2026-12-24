"""命令行：perm-check，检查操作员是否有写入操作所需的 U8 功能权限。由 u8co_cli_assist 并入。

调的是 API 服务（同 stats），不连桥，不要 U8 口令；令牌要来自信任项写了 perm_evaluate: true 的调用方。
不带范围参数时检查只读例外已开放的全部操作。
输出在服务的响应上加 problems（不存在、已停用、缺权限的操作员；一个都没检查时也写明），不为空时退出码为 1。

perm-check [--acc 801] [--operator op001] [--operation vouchers/create:sale_order] [--year 2026]
"""

from __future__ import annotations

import argparse
from typing import Any

from co.client.u8co_api_http import ApiEndpoint, add_api_args, resolve_api_token, resolve_api_url
from co.client.u8co_perm_check import check_operations, problem_lines


def add_commands(sub: Any) -> None:
    # 不收缩写：否则 --token <令牌> 会被当成 --token-file。
    cmd = sub.add_parser("perm-check", help="检查操作员是否有写入操作所需的功能权限", allow_abbrev=False)
    add_api_args(cmd)
    cmd.add_argument("--acc", action="append", help="账套号，可重复")
    cmd.add_argument("--operator", action="append", help="操作员编码，可重复")
    cmd.add_argument("--operation", action="append", help="操作编号，可重复，例如 vouchers/create:sale_order")
    cmd.add_argument("--year", type=int, help="权限年度，缺省当前年度")


def run_perm_check(parsed: argparse.Namespace) -> dict[str, Any]:
    ep = ApiEndpoint(resolve_api_url(parsed.api_url), resolve_api_token(parsed.token_file))
    reply = check_operations(
        ep,
        {"year": parsed.year, "accounts": parsed.acc, "operators": parsed.operator, "operations": parsed.operation},
    )
    return {**reply, "problems": problem_lines(reply)}
