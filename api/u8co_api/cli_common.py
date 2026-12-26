"""管理命令（u8co-api keys、oidc）共用的约定：参数错误、警告、--json 输出和退出码。

--json 输出一行纯 ASCII 的 JSON。退出码：0 成功，1 失败，2 用法不对。
"""

from __future__ import annotations

import argparse
import json
import sys
import unicodedata
from collections.abc import Callable

from u8co_api.file_store import StoreError


class Parser(argparse.ArgumentParser):
    def error(self, message: str):
        raise StoreError(f"{message}（用法见 {self.prog} --help）", "usage")


def printable(value: object) -> object:
    """文字输出前把控制字符写成 \\uXXXX：令牌和身份提供方文档里的内容不能操纵终端或伪造行。"""
    if isinstance(value, str):
        return "".join(f"\\u{ord(ch):04x}" if _control(ch) else ch for ch in value)
    if isinstance(value, dict):
        return {printable(key): printable(item) for key, item in value.items()}
    return [printable(item) for item in value] if isinstance(value, list) else value


def _control(ch: str) -> bool:
    return unicodedata.category(ch) in ("Cc", "Cf", "Cs", "Zl", "Zp")


def run(argv: list[str], execute: Callable, render: Callable[[str, dict], str]) -> int:
    """execute(argv) 解析并执行，返回（参数, 结果）；参数带 command 和 warnings。render 给出文字输出。"""
    as_json = "--json" in argv
    try:
        args, result = execute(argv)
    except StoreError as exc:
        return _failed(exc, as_json)
    # 有警告时改动已经写入：结果（含只给一次的密钥）照常给出，退出码 0。
    warning = "；".join(item for item in (result.get("warning"), *args.warnings) if item)
    if warning:
        result["warning"] = warning
    print(json.dumps(result) if as_json else render(args.command, printable(result)), flush=True)
    if warning and not as_json:
        print(f"警告：{printable(warning)}", file=sys.stderr)
    return 0


def _failed(exc: StoreError, as_json: bool) -> int:
    error = {"code": exc.code, "message": str(exc)}
    if exc.field:
        error["field"] = exc.field
    error.update(exc.detail or {})
    if as_json:
        print(json.dumps({"ok": False, "error": error}), flush=True)
    else:
        print(f"错误：{printable(str(exc))}", file=sys.stderr)
    return 2 if exc.code == "usage" else 1
