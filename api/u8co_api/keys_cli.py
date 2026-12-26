"""命令 u8co-api keys：创建、查看、停用、启用、删除、轮换调用方密钥。

密钥正文只在 create、rotate 时从标准输出给出一次，不能由参数传入。输出和退出码的约定见 cli_common。
"""

from __future__ import annotations

import argparse
import copy
import os
from collections.abc import Callable
from datetime import datetime, timedelta, timezone

from u8co_api import cli_common, keys_text
from u8co_api.caller_keys_file import (
    ALL_ACCOUNTS,
    DISABLED,
    LEVELS,
    OPTIONS,
    KeyFileError,
    format_time,
    new_id,
    new_secret,
    parse_entries,
    parse_key,
    parse_time,
    refuse_shared_names,
    secret_digest,
    token_of,
)
from u8co_api.caller_keys_store import edit_document, load_document
from u8co_api.cli_common import Parser
from u8co_api.co_stats_report import key_last_used
from u8co_api.trust import load_trust

DAYS_MAX = 36500
HOURS_MAX = 24 * DAYS_MAX


def utc_now() -> datetime:
    return datetime.now(timezone.utc)


# ---- 参数 ----


def _count(top: int) -> Callable[[str], int]:
    def convert(raw: str) -> int:
        value = int(raw) if raw.isascii() and raw.isdigit() else -1
        if not 0 <= value <= top:
            raise argparse.ArgumentTypeError(f"必须是 0 到 {top} 的整数")
        return value

    return convert


def _items(raw: str) -> list[str]:
    return [part.strip() for part in raw.split(",") if part.strip()]


def build_parser() -> argparse.ArgumentParser:
    common = Parser(add_help=False)
    common.add_argument("--file", default="", help="密钥文件，缺省取环境变量 U8CO_KEYS_FILE")
    common.add_argument("--json", action="store_true", help="输出一行 JSON")
    parser = Parser(prog="u8co-api keys", description="管理调用方密钥", allow_abbrev=False)
    commands = parser.add_subparsers(dest="command", required=True, metavar="命令")

    def add(name: str, run: Callable, text: str) -> argparse.ArgumentParser:
        found = commands.add_parser(name, parents=[common], help=text, description=text, allow_abbrev=False)
        found.set_defaults(run=run)
        return found

    _create_arguments(add("create", _create, "创建密钥；文件不存在时一并创建"))
    add("list", _list, "列出密钥").add_argument("--name", help="只列这个名称的")
    for name, run, text in (
        ("show", _show, "查看一把密钥的设置"),
        ("disable", _disable, "停用"),
        ("enable", _enable, "重新启用"),
        ("delete", _delete, "删除"),
    ):
        add(name, run, text).add_argument("id", metavar="编号")
    _rotate_arguments(add("rotate", _rotate, "按原设置创建新密钥，原密钥继续有效"))
    return parser


def _create_arguments(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--name", required=True, help="调用系统的名称；同名的多把密钥是同一个调用方")
    parser.add_argument("--accounts", required=True, help="账套号，逗号分隔；all 为 U8CO_ACCOUNTS 里的全部账套")
    for flag, text in (
        ("read", "读权限"),
        ("write", "写权限（含读）"),
        ("mgmt", "经营管理查询"),
        ("perm-evaluate", "查询其他操作员的权限"),
        ("stats", "查询调用统计"),
        ("account-ops", "测试账套维护"),
        ("on-behalf-header", "代人调用，终端用户取 U8CO_USER_HEADER 头"),
    ):
        parser.add_argument(f"--{flag}", action="store_true", help=text)
    parser.add_argument("--allow-operators", type=_items, help="只能使用这些 U8 操作员，逗号分隔")
    parser.add_argument("--deny-operators", type=_items, help="不能使用这些 U8 操作员，逗号分隔")
    parser.add_argument("--allow-ips", type=_items, help="只接受这些来源，IP 或 CIDR 网段，逗号分隔")
    _expiry_arguments(parser)


def _expiry_arguments(parser: argparse.ArgumentParser) -> argparse._MutuallyExclusiveGroup:
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--expires-days", type=_count(DAYS_MAX), metavar="N", help="N 天后到期")
    group.add_argument("--expires-at", metavar="时间", help="到期时间，如 2027-01-01T00:00:00+08:00")
    return group


def _rotate_arguments(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("id", metavar="编号")
    _expiry_arguments(parser).add_argument("--no-expiry", action="store_true", help="新密钥不设到期时间")
    parser.add_argument(
        "--old-valid-hours", type=_count(HOURS_MAX), metavar="N", help="原密钥再有效 N 小时，0 为立即失效；不写则不变"
    )


# ---- 命令：返回 --json 的结果 ----


def _create(args: argparse.Namespace, path: str) -> dict:
    row: dict = {"name": args.name}
    row.update({key: True for key in (*LEVELS, *OPTIONS) if getattr(args, key)})
    row["accounts"] = ALL_ACCOUNTS if args.accounts.strip() == ALL_ACCOUNTS else _items(args.accounts)
    operators = {"allow": args.allow_operators, "deny": args.deny_operators}
    _reject_empty(operators, args.allow_ips)
    if any(operators.values()):
        row["operators"] = {key: value for key, value in operators.items() if value}
    if args.allow_ips:
        row["allowed_ips"] = args.allow_ips
    _set_expiry(row, args)
    with edit_document(path, create=True, warnings=args.warnings) as document:
        token = _append(document, row)
    return {"ok": True, "key": view(row), "token": token}


def _reject_empty(operators: dict, ips: list[str] | None) -> None:
    # 限制参数给了空值时不能当作不限。
    named = {"--allow-operators": operators["allow"], "--deny-operators": operators["deny"], "--allow-ips": ips}
    for option, value in named.items():
        if value is not None and not value:
            raise KeyFileError(f"{option} 不能为空，不限制时不写这个参数", "usage")


def _set_expiry(row: dict, args: argparse.Namespace) -> None:
    now = utc_now()
    if args.expires_days is not None:
        row["expires_at"] = _after(now, timedelta(days=args.expires_days))
    elif args.expires_at is not None:
        row["expires_at"] = format_time(parse_time(args.expires_at, "--expires-at"))
    if "expires_at" in row and parse_time(row["expires_at"], "到期时间") <= now:
        raise KeyFileError("到期时间必须晚于当前时间")


def _after(now: datetime, span: timedelta) -> str:
    return format_time(now + span)


def _append(document: dict, row: dict) -> str:
    """补上新编号、摘要和创建时间，校验后加进文件内容，返回完整密钥。"""
    secret = new_secret()
    row["id"] = new_id({item["id"] for item in document["keys"]})
    row["secret_sha256"] = secret_digest(secret).hex()
    row["created_at"] = format_time(utc_now())
    parse_key(row, "新密钥")
    document["keys"].append(row)
    refuse_shared_names(parse_entries(document), _trust_names())
    return token_of(row["id"], secret)


def _trust_names() -> frozenset[str]:
    # 命令的环境变量里有信任配置时才核对得到；没有时由服务启动和重读时核对。
    try:
        return frozenset(entry.name for entry in load_trust(os.environ))
    except SystemExit as exc:
        raise KeyFileError(str(exc)) from None


def _list(args: argparse.Namespace, path: str) -> dict:
    rows = load_document(path)["keys"]
    keys = [view(row) for row in rows if args.name in (None, row["name"])]
    _add_last_used(keys, args.warnings)
    return {"ok": True, "file": path, "keys": keys}


def _add_last_used(keys: list[dict], warnings: list[str]) -> None:
    # 只在启用了调用统计时给 last_used_at（null 为保留期内没用过）。
    try:
        found = key_last_used(os.environ)
    except KeyFileError as exc:
        warnings.append(f"{exc}，未给出 last_used_at")
        return
    if found is None:
        return
    for key in keys:
        key["last_used_at"] = found.get(key["id"])


def _show(args: argparse.Namespace, path: str) -> dict:
    return {"ok": True, "key": view(_find(load_document(path), args.id))}


def _disable(args: argparse.Namespace, path: str) -> dict:
    return _set_disabled(args, path, True)


def _enable(args: argparse.Namespace, path: str) -> dict:
    return _set_disabled(args, path, False)


def _set_disabled(args: argparse.Namespace, path: str, value: bool) -> dict:
    with edit_document(path, warnings=args.warnings) as document:
        row = _find(document, args.id)
        row["disabled"] = value
    return {"ok": True, "key": view(row)}


def _delete(args: argparse.Namespace, path: str) -> dict:
    with edit_document(path, warnings=args.warnings) as document:
        row = _find(document, args.id)
        document["keys"].remove(row)
    return {"ok": True, "key": view(row)}


def _rotate(args: argparse.Namespace, path: str) -> dict:
    with edit_document(path, warnings=args.warnings) as document:
        old = _find(document, args.id)
        if view(old)["state"] == DISABLED:
            raise KeyFileError("已停用的密钥不能轮换，先启用它或创建新密钥")
        fresh = copy.deepcopy(old)
        dated = fresh.pop("expires_at", None) is not None
        if dated and args.expires_days is None and args.expires_at is None and not args.no_expiry:
            raise KeyFileError("原密钥有到期时间，用 --expires-days、--expires-at 或 --no-expiry 指定新密钥的", "usage")
        _set_expiry(fresh, args)
        token = _append(document, fresh)
        if args.old_valid_hours is not None:
            _shorten(old, _after(utc_now(), timedelta(hours=args.old_valid_hours)))
    return {"ok": True, "key": view(fresh), "token": token, "old": view(old)}


def _shorten(row: dict, until: str) -> None:
    # 只会提前到期，不会延长。
    current = row.get("expires_at")
    if current is None or parse_time(until, "到期时间") < parse_time(current, "到期时间"):
        row["expires_at"] = until


def _find(document: dict, key_id: str) -> dict:
    for row in document["keys"]:
        if row["id"] == key_id:
            return row
    raise KeyFileError("没有这个编号的密钥", "not_found")


def view(row: dict) -> dict:
    """一把密钥的对外内容：不含摘要，时间统一为 UTC。"""
    entry = parse_key(row, "密钥")
    operators = row.get("operators") if entry.operators is not None else None
    return {
        "id": entry.id,
        "name": entry.name,
        "state": entry.state(utc_now()),
        **{key: getattr(entry, key) for key in (*LEVELS, *OPTIONS)},
        "accounts": ALL_ACCOUNTS if entry.accounts is None else list(entry.accounts),
        "operators": operators and {key: list(operators.get(key) or ()) for key in ("allow", "deny")},
        "allowed_ips": row.get("allowed_ips"),
        "expires_at": None if entry.expires_at is None else format_time(entry.expires_at),
        "disabled": entry.disabled,
        "created_at": format_time(parse_time(row["created_at"], "created_at")),
    }


# ---- 入口 ----


def _execute(argv: list[str]) -> tuple[argparse.Namespace, dict]:
    args = build_parser().parse_args(argv)
    path = (args.file or os.environ.get("U8CO_KEYS_FILE", "")).strip()
    if not path:
        raise KeyFileError("未指定密钥文件：请设置环境变量 U8CO_KEYS_FILE 或使用 --file", "usage")
    return args, run(args, path)


def run(args: argparse.Namespace, path: str) -> dict:
    """执行已解析的命令；初始化命令（setup_apply）也用它建第一把密钥。"""
    args.warnings = []
    return args.run(args, path)


def main(argv: list[str]) -> int:
    return cli_common.run(argv, _execute, keys_text.render)
