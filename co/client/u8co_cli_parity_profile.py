"""命令行：单据画像（parity-profile build / diff）与账套设置指纹（settings-fingerprint）。由 u8co_cli_assist 并入。

parity-profile build --acc 801 --operator op001 --route invoice_from_dispatch --from 2026-01-01 --to 2026-06-30 [--exclude-file ids.txt]
parity-profile diff old.json new.json
settings-fingerprint --acc 801 [--detail --part bank --offset 0 --limit 500]
"""

from __future__ import annotations

import argparse
import datetime as dt
from typing import Any

from co.client.u8co_cli import _BASE_HELP
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_parity_profile import (
    PARITY_PROFILE_ROUTES,
    SETTINGS_FINGERPRINT_PARTS,
    diff_profiles,
    load_profile_file,
    parse_exclude_file,
)


def add_commands(sub: Any) -> None:
    profile = sub.add_parser("parity-profile", help="生成或对比单据画像")
    inner = profile.add_subparsers(dest="profile_command", required=True)
    build = inner.add_parser("build", help="从 U8 服务器统计手工单据并生成画像 JSON")
    today = dt.date.today()
    build.add_argument("--base-url", default=None, help=_BASE_HELP)
    build.add_argument("--acc", required=True)
    build.add_argument("--year", default=str(today.year))
    build.add_argument("--operator", required=True)
    build.add_argument("--date", default=today.isoformat())
    build.add_argument("--route", required=True, choices=PARITY_PROFILE_ROUTES)
    build.add_argument("--from", dest="date_from", required=True, metavar="YYYY-MM-DD")
    build.add_argument("--to", dest="date_to", required=True, metavar="YYYY-MM-DD")
    build.add_argument("--exclude-file", default=None, help="每行一个要排除的目标单据主键（可含 # 注释）")

    diff = inner.add_parser("diff", help="离线对比两份单据画像 JSON")
    diff.add_argument("old_file", metavar="OLD_JSON")
    diff.add_argument("new_file", metavar="NEW_JSON")

    fp = sub.add_parser("settings-fingerprint", help="获取账套 U8 设置指纹（不需要口令）")
    fp.add_argument("--base-url", default=None, help=_BASE_HELP)
    fp.add_argument("--acc", required=True)
    fp.add_argument("--detail", action="store_true", help="分页拉取单个分块的规范行")
    fp.add_argument("--part", choices=SETTINGS_FINGERPRINT_PARTS, default=None)
    fp.add_argument("--offset", type=int, default=None)
    fp.add_argument("--limit", type=int, default=None)


def run_profile_diff(old_path: str, new_path: str) -> str:
    return diff_profiles(load_profile_file(old_path), load_profile_file(new_path))


def run_settings_fingerprint(client: U8CoClient, parsed: argparse.Namespace) -> dict[str, Any]:
    detail: dict[str, Any] | None = None
    if parsed.detail:
        detail = {"detail": True, "part": parsed.part, "offset": parsed.offset, "limit": parsed.limit}
    elif parsed.part is not None or parsed.offset is not None or parsed.limit is not None:
        raise ValueError("未指定 --detail 时不能传 --part / --offset / --limit")
    return client.settings_fingerprint(parsed.acc, detail)


def _cmd_build(client: U8CoClient, call: U8Call, parsed: argparse.Namespace) -> dict[str, Any]:
    exclude_ids = parse_exclude_file(parsed.exclude_file) if parsed.exclude_file else None
    return client.parity_profile(call, parsed.route, (parsed.date_from, parsed.date_to), exclude_ids)


HANDLERS = {"parity-profile": _cmd_build}
