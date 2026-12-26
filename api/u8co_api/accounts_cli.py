"""命令 u8co-api accounts：按当前服务配置向桥查询已配置账套的名称。

只读，不登录 U8，不输出密钥。--json 输出一行纯 ASCII 的 JSON，供管理工具解析。
退出码：0 成功，1 失败，2 用法不对。
"""

from __future__ import annotations

import argparse

from u8co_api import cli_common
from u8co_api.cli_common import Parser
from u8co_api.co_client import build_bridge, build_routes, group_by_bridge
from u8co_api.co_service import read_unlogged
from u8co_api.config import Settings, load_settings
from u8co_api.errors import ApiError
from u8co_api.file_store import StoreError

ACCOUNTS_TIMEOUT = 10.0


def build_parser() -> argparse.ArgumentParser:
    parser = Parser(prog="u8co-api accounts", description="查询已配置账套的名称", allow_abbrev=False)
    parser.add_argument("--json", action="store_true", help="输出一行 JSON")
    return parser


def _settings() -> Settings:
    try:
        return load_settings()
    except SystemExit as exc:
        raise StoreError(str(exc), "config_invalid") from None


def run(settings: Settings) -> dict:
    if not settings.enabled:
        raise StoreError("CO 接口未启用", "unavailable")
    default_bridge = build_bridge(settings)
    if default_bridge is None:
        raise StoreError("CO 桥未配置", "unavailable")
    routes = build_routes(settings)
    found: dict[str, str] = {}
    for bridge, accounts in group_by_bridge(settings.accounts, lambda acc: routes.bridge_for(acc, default_bridge)):
        try:
            result = read_unlogged(lambda b=bridge, a=accounts: b.account_sets(a, timeout=ACCOUNTS_TIMEOUT), "账套清单")
        except ApiError as exc:
            raise StoreError(exc.message, exc.code) from None
        for row in result.get("accounts") or []:
            acc = row.get("acc")
            if acc in accounts:
                name = row.get("name")
                found[acc] = name if isinstance(name, str) else ""
    return {"ok": True, "accounts": [{"acc": acc, "name": found[acc]} for acc in sorted(found)]}


def render(_command: str, result: dict) -> str:
    rows = result["accounts"]
    if not rows:
        return "暂无账套。"
    return "\n".join(f"{row['acc']} {row['name']}".rstrip() for row in rows)


def _execute(argv: list[str]) -> tuple[argparse.Namespace, dict]:
    args = build_parser().parse_args(argv)
    args.command = "accounts"
    args.warnings = []
    return args, run(_settings())


def main(argv: list[str]) -> int:
    return cli_common.run(argv, _execute, render)
