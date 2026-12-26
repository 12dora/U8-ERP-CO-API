"""u8co-api policy：查看、校验和修改写入策略，JSON 与桥 --write-policy 相同。文件取 U8CO_WRITE_POLICY_FILE。

不调用服务接口；改好的文件由运行中的服务按 reloadSeconds 重读。
"""

from __future__ import annotations

import argparse
import json
import os
import re
import secrets
import sys
from collections.abc import Sequence
from datetime import datetime

from u8co_api import secure_files
from u8co_api.config import DEFAULT_TIMEZONE, parse_accounts, parse_zone
from u8co_api.readonly_exceptions import parse_exceptions
from u8co_api.write_policy import ENV, SIZE_LIMIT
from u8co_api.write_policy_manage import (
    Present,
    Refused,
    apply,
    check,
    draft,
    holding,
    previous,
    read,
    require_revision,
)
from u8co_api.write_policy_view import Site, show

USAGE = """\
用法：
  u8co-api policy show
  u8co-api policy check [--file 路径]        新的策略文档从标准输入读，与现有的比较
  u8co-api policy set [--confirm 项,项]      同上，写入；放宽项要逐个点名
                                            没设置 U8CO_WRITE_POLICY_FILE 时用 --file 给出策略文件：已有的先比较，
                                            没有的新建（再让变量指向它）
                                            --expect 现有文件的 SHA-256（没有文件写 none）：不一致时拒绝；
                                            取自 show --json 的 revision
  u8co-api policy draft --freeze all|801,802|none [--reason 原因]   只生成文档
  u8co-api policy freeze all|801,802 [--reason 原因]
  u8co-api policy unfreeze
  u8co-api policy undo [--confirm 项,项]     换回上一版
  每条命令可加 --json
退出码：0 成功，1 意外错误、命令行写法错误或 --expect 不一致，2 执行了但结果为否，3 无权读写"""
_EXITS = {"usage": 1, "internal": 1, "conflict": 1, "access_denied": 3}


def main(argv: Sequence[str]) -> int:
    body = _result(argv)
    if "--json" in argv:
        print(_json_text(body))
    else:
        print(_text(body), file=sys.stdout if body["ok"] else sys.stderr)
    return 0 if body["ok"] else _EXITS.get(body["code"], 2)


def _json_text(body: dict) -> str:
    """Decimal 按原数写成 JSON 数字：json 模块只能经 float 写，位数多时会变。"""
    mark = secrets.token_hex(8)
    text = json.dumps(body, ensure_ascii=True, separators=(",", ":"), default=lambda value: f"{mark}{value:f}{mark}")
    return re.sub(f'"{mark}([0-9.]+){mark}"', r"\1", text)


def _result(argv: Sequence[str]) -> dict:
    try:
        args = _parse(argv)
        return {"ok": True, **_COMMANDS[args.command](args)}
    except Refused as exc:
        return {"ok": False, "code": exc.code, "message": str(exc), **exc.extra}
    except (PermissionError, secure_files.UnsafePath) as exc:
        return {"ok": False, "code": "access_denied", "message": f"无法读取策略文件（{exc.strerror}）"}
    except Exception as exc:  # 与桥一致：意外错误只报类型
        return {"ok": False, "code": "internal", "message": f"执行失败：{type(exc).__name__}"}


class _Parser(argparse.ArgumentParser):
    def error(self, message: str) -> None:
        raise Refused("usage", f"命令行写法错误：{message}\n{USAGE}")


def _parse(argv: Sequence[str]) -> argparse.Namespace:
    parser = _Parser(prog="u8co-api policy", usage=USAGE, add_help=True)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in _COMMANDS:
        command = commands.add_parser(name)
        command.add_argument("--json", action="store_true")
        if name in ("set", "freeze", "unfreeze", "undo"):
            command.add_argument("--confirm", default="")
        if name in ("check", "set"):
            command.add_argument("--file", default="")
        if name == "set":
            command.add_argument("--expect")
        if name == "draft":
            command.add_argument("--freeze", required=True)
        if name == "freeze":
            command.add_argument("target")
        if name in ("draft", "freeze"):
            command.add_argument("--reason")
    return parser.parse_args(list(argv))


def _path(args: argparse.Namespace) -> str:
    """策略文件：环境变量指向的；没设时是 --file 给的。"""
    path, given = os.environ.get(ENV, "").strip(), getattr(args, "file", "")
    if path and given and os.path.abspath(path) != os.path.abspath(given):
        raise Refused("bad_request", f"已设置 {ENV}，--file 仅在未设置该变量时使用")
    return path or given


def _present(args: argparse.Namespace) -> Present:
    return read(_path(args), enabled=bool(os.environ.get(ENV, "").strip()))


def _confirmed(args: argparse.Namespace) -> set[str]:
    return {item.strip() for item in args.confirm.split(",") if item.strip()}


def _document() -> str:
    raw = sys.stdin.buffer.read(SIZE_LIMIT + 4)
    try:
        return raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise Refused("bad_input", "标准输入必须是 UTF-8 文本") from exc


def _site() -> Site:
    try:
        accounts = parse_accounts(os.environ.get("U8CO_ACCOUNTS", "").strip())
        read_only = parse_accounts(os.environ.get("U8CO_READONLY_ACCOUNTS", "").strip())
        rules = parse_exceptions(os.environ.get("U8CO_READONLY_EXCEPTIONS", "").strip(), read_only)
    except SystemExit as exc:
        raise Refused("config_invalid", str(exc)) from exc
    return Site(accounts, read_only, frozenset(acc for rule in rules for acc in rule.accounts))


def _now() -> datetime:
    try:
        zone = parse_zone(os.environ.get("U8CO_TIMEZONE", "").strip() or DEFAULT_TIMEZONE)
    except SystemExit as exc:
        raise Refused("config_invalid", str(exc)) from exc
    return datetime.now(zone).replace(tzinfo=None)


def _show(args: argparse.Namespace) -> dict:
    return show(_present(args), _site(), _now(), os.path.isfile)


def _check(args: argparse.Namespace) -> dict:
    return check(_present(args), _document())


def _set(args: argparse.Namespace) -> dict:
    # 先读全输入再加锁：等输入期间别的命令可能改过文件。
    text = _document()
    with holding(_path(args)):
        present = _present(args)
        require_revision(present, args.expect)
        return apply(present, text, _confirmed(args))


def _draft(args: argparse.Namespace) -> dict:
    return {"document": draft(_present(args), args.freeze, args.reason)}


def _freeze(args: argparse.Namespace) -> dict:
    if args.target == "none":
        raise Refused("bad_request", "解除冻结用 unfreeze")
    with holding(_path(args)):
        present = _present(args)
        return apply(present, draft(present, args.target, args.reason), _confirmed(args))


def _unfreeze(args: argparse.Namespace) -> dict:
    with holding(_path(args)):
        present = _present(args)
        text = draft(present, "none", None)
        if text is None:
            return {"changed": False, "differences": [], "file": None, "activated": False, "restart_required": False}
        # 解除冻结本身就是确认。
        found = check(present, text)["differences"]
        confirm = _confirmed(args) | {d["id"] for d in found if d["id"].startswith("freeze.")}
        return apply(present, text, confirm)


def _undo(args: argparse.Namespace) -> dict:
    with holding(_path(args)):
        present = _present(args)
        return apply(present, previous(present), _confirmed(args))


_COMMANDS = {
    "show": _show,
    "check": _check,
    "set": _set,
    "draft": _draft,
    "freeze": _freeze,
    "unfreeze": _unfreeze,
    "undo": _undo,
}


def _text(body: dict) -> str:
    lines = [] if body["ok"] else [body["message"]]
    if "accounts" in body:
        lines.extend(_show_text(body))
    for item in body.get("differences", []):
        lines.append(("[放宽] " if item["widens"] else "       ") + item["id"] + "  " + item["text"])
    if "document" in body and "accounts" not in body:
        lines.append(body["document"] or "未启用策略，无需解除")
    if body["ok"] and "changed" in body:
        lines.append("文件内容有变化" if body["changed"] else "没有变化")
    return "\n".join(lines)


def _show_text(body: dict) -> list[str]:
    frozen = "全部" if body["freeze"]["global"] else "、".join(body["freeze"]["accounts"]) or "无"
    lines = [
        f"状态 {body['state']}，文件 {body['file'] or '（未启用）'}",
        f"冻结：{frozen}；此刻{'可写' if body['window_open'] else '不在可写时段'}；未列出的账套 {body['unlisted']}",
    ]
    if body["error"]:
        lines.append(body["error"])
    for account in body["accounts"]:
        allowed = "；".join(
            item["label"] + "（" + "、".join(op["label"] for op in item["ops"]) + "）" for item in account["allow"]
        )
        mark = "（只读）" if account["read_only"] else ""
        lines.append(f"账套 {account['acc']}{mark}：{allowed or '不放行任何写入'}")
    return lines
