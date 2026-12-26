"""命令 u8co-api oidc：查看和修改 OIDC 信任项，检查身份提供方，试验访问令牌。

条目用标准输入的 JSON 给出，令牌也只从标准输入读。输出和退出码的约定见 cli_common。
U8CO_OIDC_* 定义的项取本命令自己的环境变量，只读。
"""

from __future__ import annotations

import argparse
import json
import os
import sys
from collections.abc import Callable
from dataclasses import fields

from u8co_api import cli_common, oidc_discover, oidc_presets, oidc_text, oidc_token
from u8co_api.caller_keys_file import KeyEntry, parse_entries
from u8co_api.caller_keys_store import load_document
from u8co_api.cli_common import Parser
from u8co_api.file_store import StoreError
from u8co_api.trust import (
    FIELDS,
    TrustEntry,
    TrustError,
    check_entry,
    check_unique,
    env_entries,
    read_trust_file,
    trust_path,
)
from u8co_api.trust_store import check_rows, edit_rows, load_rows, refuse_key_names

INPUT_LIMIT = 65536


def build_parser() -> argparse.ArgumentParser:
    common = Parser(add_help=False)
    common.add_argument("--json", action="store_true", help="输出一行 JSON")
    filed = Parser(add_help=False, parents=[common])
    filed.add_argument("--file", default="", help="信任配置文件，缺省取环境变量 U8CO_TRUST_FILE")
    parser = Parser(prog="u8co-api oidc", description="管理 OIDC 信任项", allow_abbrev=False)
    commands = parser.add_subparsers(dest="command", required=True, metavar="命令")

    def add(name: str, run: Callable, text: str, parent: argparse.ArgumentParser = filed) -> argparse.ArgumentParser:
        found = commands.add_parser(name, parents=[parent], help=text, description=text, allow_abbrev=False)
        found.set_defaults(run=run)
        return found

    add("list", _list, "列出信任项")
    for name, run, text in (
        ("show", _show, "查看一个信任项"),
        ("delete", _delete, "删除"),
        ("disable", _disable, "停用"),
        ("enable", _enable, "重新启用"),
    ):
        add(name, run, text).add_argument("name", metavar="名称")
    created = add("add", _add, "从标准输入的 JSON 对象新增一项；文件不存在时一并创建")
    changed = add("update", _update, "按标准输入的 JSON 对象修改：给出的字段替换，null 删除，其余不变")
    changed.add_argument("name", metavar="名称")
    for found in (created, changed):
        found.add_argument("--keys-file", default="", help="核对名称用的调用方密钥文件，缺省取 U8CO_KEYS_FILE")
    found = add("discover", _discover, "读取身份提供方的发现文档和签名公钥", common)
    found.add_argument("--issuer", required=True, help="发行者地址（https）")
    found.add_argument("--allow-insecure-http", action="store_true", help="允许 jwks_uri 用 http")
    add("test-token", _test_token, "验证标准输入里的访问令牌，给出命中的信任项和权限")
    add("presets", _presets, "常见身份提供方的填写方法", common)
    return parser


# ---- 读 ----


def _path(args: argparse.Namespace) -> str:
    return args.file.strip() or trust_path(os.environ)


def _file_rows(args: argparse.Namespace) -> list:
    path = _path(args)
    if os.path.isfile(path):
        return load_rows(path)
    args.warnings.append(f"信任配置文件不存在: {path}")
    return []


def _all(args: argparse.Namespace) -> list[tuple[TrustEntry, dict | None]]:
    rows = [(check_entry(row), row) for row in _file_rows(args)]
    return [*rows, *((entry, None) for entry in env_entries(os.environ))]


def view(entry: TrustEntry, row: dict | None) -> dict:
    """一个信任项的对外内容：各字段的生效值；操作员编码按文件里的写法。"""
    out = {"name": entry.name, "source": entry.source, "disabled": entry.disabled}
    for item in fields(entry):
        value = getattr(entry, item.name)
        out.setdefault(item.name, list(value) if isinstance(value, tuple) else value)
    if entry.operators is not None:
        written = (row or {}).get("operators") or {}
        out["operators"] = {key: list(written.get(key) or ()) for key in ("allow", "deny")}
    return out


def _list(args: argparse.Namespace) -> dict:
    found = _all(args)
    try:
        check_unique(tuple(entry for entry, _row in found))
    except TrustError as exc:
        args.warnings.append(f"{exc}；服务不接受这份配置")
    path = _path(args)
    if os.path.isfile(path):
        args.warnings.append(read_trust_file(path)[1])
    return {"ok": True, "file": path, "entries": [view(entry, row) for entry, row in found]}


def _show(args: argparse.Namespace) -> dict:
    for entry, row in _all(args):
        if entry.name == args.name:
            return {"ok": True, "entry": view(entry, row)}
    raise TrustError("没有这个名称的信任项", "not_found")


# ---- 写 ----


def _add(args: argparse.Namespace) -> dict:
    item = _stdin_object()
    fixed = env_entries(os.environ)
    with edit_rows(_path(args), fixed, create=True, warnings=args.warnings) as rows:
        row = _stored(item)
        rows.append(row)
        _check_names(args, rows, fixed)
    return {"ok": True, "entry": view(check_entry(row), row)}


def _update(args: argparse.Namespace) -> dict:
    patch = _stdin_object()

    def change(rows: list, index: int, fixed: tuple[TrustEntry, ...]) -> dict:
        merged = dict(rows[index])
        if "name" in patch or "caller" in patch:
            merged.pop("name", None)
            merged.pop("caller", None)
        merged.update(patch)
        rows[index] = _renamed_refused(_stored(merged), args.name)
        _check_names(args, rows, fixed)
        return rows[index]

    return _edit(args, change)


def _renamed_refused(row: dict, name: str) -> dict:
    # name 是调用方身份：幂等记录、限流、只读例外都按它认，改名会让重试的写请求再执行一次。
    if check_entry(row).name != name:
        message = "name 是调用方身份，不能修改；要用新名称时先 delete 删除这一项，再用 add 新建"
        raise TrustError(message, field="name")
    return row


def _delete(args: argparse.Namespace) -> dict:
    return _edit(args, lambda rows, index, _fixed: rows.pop(index))


def _disable(args: argparse.Namespace) -> dict:
    return _set_disabled(args, True)


def _enable(args: argparse.Namespace) -> dict:
    return _set_disabled(args, False)


def _set_disabled(args: argparse.Namespace, value: bool) -> dict:
    def change(rows: list, index: int, _fixed: tuple) -> dict:
        rows[index] = dict(rows[index], disabled=value)
        return rows[index]

    return _edit(args, change)


def _edit(args: argparse.Namespace, change: Callable) -> dict:
    """加锁找到 args.name 那一项，change(各项, 下标, 环境变量项) 改完返回要展示的那一项。"""
    path, fixed = _path(args), env_entries(os.environ)
    if not os.path.isfile(path):
        _index([], args.name, fixed)
    with edit_rows(path, fixed, warnings=args.warnings) as rows:
        row = change(rows, _index(rows, args.name, fixed), fixed)
    return {"ok": True, "entry": view(check_entry(row), row)}


def _index(rows: list, name: str, fixed: tuple[TrustEntry, ...]) -> int:
    for index, row in enumerate(rows):
        if check_entry(row).name == name:
            return index
    if any(entry.name == name for entry in fixed):
        raise TrustError("这一项由环境变量 U8CO_OIDC_* 定义，只读；改环境变量后重启服务", "read_only")
    raise TrustError("没有这个名称的信任项", "not_found")


def _stored(item: dict) -> dict:
    """校验一项，返回写进文件的内容：null 和空字符串表示不设，不写。"""
    unknown = sorted(set(item) - FIELDS)
    if unknown:
        raise TrustError(f"信任配置有未知字段: {', '.join(unknown)}", field=unknown[0])
    row = {key: value for key, value in item.items() if value is not None}
    check_entry(row)
    return {key: value for key, value in row.items() if value != ""}


def _check_names(args: argparse.Namespace, rows: list, fixed: tuple[TrustEntry, ...]) -> None:
    refuse_key_names(check_rows(rows, fixed), _key_entries(args))


def _key_entries(args: argparse.Namespace) -> tuple[KeyEntry, ...]:
    path = (args.keys_file or os.environ.get("U8CO_KEYS_FILE", "")).strip()
    if not path or not os.path.exists(path):
        return ()
    return parse_entries(load_document(path))


# ---- 标准输入 ----


def _stdin() -> str:
    raw = sys.stdin.buffer.read(INPUT_LIMIT + 1)
    if len(raw) > INPUT_LIMIT:
        raise StoreError("标准输入超过 64 KiB")
    try:
        return raw.decode("utf-8-sig")
    except UnicodeDecodeError:
        raise StoreError("标准输入不是 UTF-8 编码") from None


def _stdin_object() -> dict:
    text = _stdin()
    if not text.strip():
        raise StoreError("从标准输入给出信任项的 JSON 对象", "usage")
    try:
        found = json.loads(text, object_pairs_hook=_unique)
    except json.JSONDecodeError as exc:
        raise StoreError(f"标准输入第 {exc.lineno} 行不是合法的 JSON") from None
    except (ValueError, RecursionError):
        raise StoreError("标准输入不是合法的 JSON") from None
    if not isinstance(found, dict):
        raise StoreError("标准输入应是一个 JSON 对象")
    return found


def _unique(pairs: list[tuple[str, object]]) -> dict:
    found = dict(pairs)
    if len(found) != len(pairs):
        raise StoreError("标准输入里有重复的字段")
    return found


# ---- 提供方和令牌 ----


def _discover(args: argparse.Namespace) -> dict:
    return oidc_discover.discover(args.issuer.strip(), args.allow_insecure_http)


def _test_token(args: argparse.Namespace) -> dict:
    token = _stdin()
    entries = check_rows(_file_rows(args), env_entries(os.environ))
    return oidc_token.check_token(token, entries, os.environ)


def _presets(_args: argparse.Namespace) -> dict:
    return {"ok": True, "presets": list(oidc_presets.PRESETS)}


# ---- 入口 ----


def _execute(argv: list[str]) -> tuple[argparse.Namespace, dict]:
    try:
        args = build_parser().parse_args(argv)
    except StoreError:
        # 参数错误的说明会带上原文：test-token 的参数可能就是令牌，不回显。
        if "test-token" not in argv:
            raise
        raise StoreError("test-token 只从标准输入读令牌，只接受 --file、--json", "usage") from None
    args.warnings = []
    return args, args.run(args)


def main(argv: list[str]) -> int:
    return cli_common.run(argv, _execute, oidc_text.render)
