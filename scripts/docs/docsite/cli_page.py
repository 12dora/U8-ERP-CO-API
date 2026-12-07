"""命令行页（guide/cli.md）：从 co/client 的 argparse 解析器（prog u8co_client）生成。"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

from docsite.text import md_cell

# 命令名前缀 → 分组标题（顺序即页面顺序）；没有前缀匹配的归「单据」。
GROUPS = (
    ("wf-", "审批流"),
    ("gl-", "总账"),
    ("arc-", "基础档案"),
    ("report-", "报表"),
    ("openings-", "期初与期末"),
    ("periods-", "期初与期末"),
    ("ia-", "存货核算"),
    ("fa-", "固定资产"),
)
DEFAULT_GROUP = "单据"
SYSTEM = {"health", "login-check", "meta", "meta-fields", "meta-view", "compat", "stats", "resolve", "idem-get"}
SYSTEM_GROUP = "系统与辅助"
# 登录参数：命令同时收齐这五个时才省略，改写成「另收登录参数」；其余参数（幂等键、预演等）每个命令各自列出。
LOGIN_FLAGS = ("--base-url", "--acc", "--year", "--operator", "--date")
TABLE_HEAD = ["| 参数 | 必填 | 取值 | 说明 |", "|---|---|---|---|"]


def load_parser(repo_root: Path) -> argparse.ArgumentParser:
    """导入 co.client.u8co_cli._parser（需要 cryptography）。"""
    if str(repo_root) not in sys.path:
        sys.path.insert(0, str(repo_root))
    from co.client.u8co_cli import _parser

    return _parser()


def _subparsers(parser: argparse.ArgumentParser):
    for action in parser._actions:
        if isinstance(action, argparse._SubParsersAction):
            return action
    raise ValueError("解析器没有子命令")


def _group(name: str) -> str:
    if name in SYSTEM:
        return SYSTEM_GROUP
    for prefix, title in GROUPS:
        if name.startswith(prefix):
            return title
    return DEFAULT_GROUP


def _visible(cmd: argparse.ArgumentParser) -> list[argparse.Action]:
    return [a for a in cmd._actions
            if not isinstance(a, (argparse._HelpAction, argparse._SubParsersAction)) and a.help != argparse.SUPPRESS]


def _nested(cmd: argparse.ArgumentParser):
    for action in cmd._actions:
        if isinstance(action, argparse._SubParsersAction):
            return action
    return None


def _flag(action: argparse.Action) -> str:
    return action.option_strings[-1] if action.option_strings else action.dest


def _has_login(cmd: argparse.ArgumentParser) -> bool:
    return set(LOGIN_FLAGS) <= {_flag(a) for a in _visible(cmd)}


def _arg_row(action: argparse.Action) -> str:
    name = ", ".join(action.option_strings) or action.dest
    values = ""
    if action.choices:
        values = "、".join(f"`{c}`" for c in action.choices)
    elif action.nargs == 0:
        values = "开关"
    elif action.default not in (None, argparse.SUPPRESS):
        values = f"缺省 `{action.default}`"
    required = "是" if action.required else ""
    return f"| `{md_cell(name)}` | {required} | {md_cell(values)} | {md_cell(action.help or '')} |"


def _login_rows(commands: dict[str, argparse.ArgumentParser]) -> list[str]:
    for cmd in commands.values():
        if _has_login(cmd):
            by_flag = {_flag(a): a for a in _visible(cmd)}
            return [_arg_row(by_flag[flag]) for flag in LOGIN_FLAGS]
    return []


def _command(title: str, anchor: str, cmd: argparse.ArgumentParser, help_text: str, level: int = 3) -> list[str]:
    """一个命令（或嵌套子命令）的小节：说明、参数表；有嵌套子命令时逐个往下一级展开。"""
    out = [f"{'#' * level} {title} {{#cmd-{anchor}}}", ""]
    text = help_text or cmd.description or ""
    if text:
        out += [text, ""]
    login = _has_login(cmd)
    rows = [_arg_row(a) for a in _visible(cmd) if not (login and _flag(a) in LOGIN_FLAGS)]
    if rows:
        out += TABLE_HEAD + rows + [""]
    if login:
        out += ["另收[登录参数](#common-args)。", ""]
    nested = _nested(cmd)
    if nested is not None:
        helps = {a.dest: a.help or "" for a in nested._choices_actions}
        for name, child in nested.choices.items():
            out += _command(f"{title} {name}", f"{anchor}-{name}", child, helps.get(name, ""), min(level + 1, 6))
    return out


def build_cli(parser: argparse.ArgumentParser) -> str:
    sub = _subparsers(parser)
    helps = {a.dest: a.help or "" for a in sub._choices_actions}
    commands = dict(sub.choices)
    out = [
        f"用法：`python3 -m co.client.u8co_client <命令> [参数]`（程序名 `{parser.prog}`，需要 cryptography）。"
        "口令和令牌只从终端或配置读取，不能写在参数里。",
        "",
    ]
    if parser.description:
        out += [parser.description, ""]
    login = _login_rows(commands)
    if login:
        out += ["## 登录参数 {#common-args}", "", "收齐下列参数的命令在各自小节里写「另收登录参数」。", ""]
        out += TABLE_HEAD + login + [""]
    order = [DEFAULT_GROUP] + [title for _, title in GROUPS] + [SYSTEM_GROUP]
    for title in dict.fromkeys(order):
        names = [n for n in commands if _group(n) == title]
        if not names:
            continue
        out += [f"## {title}", ""]
        for name in names:
            out += _command(name, name, commands[name], helps.get(name, ""))
    return "\n".join(out).rstrip() + "\n"
