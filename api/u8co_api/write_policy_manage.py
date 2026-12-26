"""写入策略文件的读取、校验、冻结改写与写入（u8co-api policy 用），与桥 --write-policy 同一套规则。

修改时先读全输入，再加锁、重读、比较、替换。文件经 secure_files 原子替换，沿用原属主和访问权限；上一版只留内容有效的，
在 <文件>.prev（只退一步）。
"""

from __future__ import annotations

import hashlib
import json
import os
import re
from collections.abc import Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timezone

from u8co_api import secure_files
from u8co_api.write_policy import ENV, INVALID, OFF, SIZE_LIMIT, decode
from u8co_api.write_policy_diff import differences
from u8co_api.write_policy_parse import OPEN_DOCUMENT, PolicyError, Snapshot, parse

ON = "on"
PREVIOUS = ".prev"
NO_FILE = "none"
LOCK_WAIT = 10.0
# 服务账户要读得到：新文件 0644，已有文件沿用原权限。
_ACCESS = secure_files.Access(0o644, keep=0o666, private=False)
_ACC = re.compile(r"[0-9]{3}\Z")


class Refused(Exception):
    """命令执行了但结果为否：code、中文消息和随结果返回的字段。"""

    def __init__(self, code: str, message: str, **extra) -> None:
        super().__init__(message)
        self.code = code
        self.extra = extra


@dataclass(frozen=True)
class Present:
    """现有的策略。state：off（没有设环境变量）、on、invalid（内容无效或文件缺失）。"""

    state: str
    path: str = ""
    document: str | None = None
    snapshot: Snapshot | None = None
    error: str | None = None
    # 文件原始字节的 SHA-256；没有文件时为 none。
    revision: str = NO_FILE


def snapshot_of(text: str) -> Snapshot:
    """用服务的解析器校验一份文档。"""
    try:
        if len(text.encode("utf-8")) > SIZE_LIMIT:
            raise PolicyError("文件超过 1 MiB")
        return parse(text, datetime.now(timezone.utc))
    except PolicyError as exc:
        raise Refused("policy_invalid", str(exc)) from exc


def read(path: str, enabled: bool = True) -> Present:
    """enabled 为假：不知道服务有没有启用这个文件，文件不存在时才算没有启用。"""
    # 读完整个文件：revision 要与别的程序算出的一致。
    raw = secure_files.read(path) if path else None
    if raw is None:
        if not (path and enabled):
            return Present(OFF, path)
        return Present(INVALID, path, error="策略文件不存在：所有写入都会被拒绝")
    revision = hashlib.sha256(raw).hexdigest()
    try:
        text = decode(raw)
    except PolicyError as exc:
        return Present(INVALID, path, error=str(exc), revision=revision)
    try:
        return Present(ON, path, text, snapshot_of(text), revision=revision)
    except Refused as exc:
        return Present(INVALID, path, text, error=str(exc), revision=revision)


def require_revision(present: Present, expected: str | None) -> None:
    """set --expect：现有文件不是调用方核对过的那份时拒绝。在 holding 内调用。"""
    if expected is not None and expected.lower() != present.revision:
        raise Refused("conflict", "写入策略已被其他会话修改，请重新核对后再保存")


@contextmanager
def holding(path: str) -> Iterator[None]:
    """修改策略期间的独占锁，从重读现有文件到换上新文件。"""
    if not path:
        yield
        return
    try:
        handle = secure_files.acquire(secure_files.resolve(path), LOCK_WAIT)
    except secure_files.Busy as exc:
        raise Refused("locked", "另一个命令正在修改写入策略，稍后重试") from exc
    except OSError as exc:
        raise _failure(exc) from exc
    try:
        yield
    finally:
        secure_files.release(handle)


def _failure(exc: OSError) -> Refused:
    reason = exc.strerror or type(exc).__name__
    code = "access_denied" if isinstance(exc, (PermissionError, secure_files.UnsafePath)) else "write_failed"
    return Refused(code, f"策略文件写入失败（{reason}），原文件未改")


def check(present: Present, text: str) -> dict:
    """校验新文档并与现有策略比较：{state, changed, differences}。"""
    new = snapshot_of(text)
    old = snapshot_of(OPEN_DOCUMENT) if present.state == OFF else present.snapshot
    return {"state": present.state, "changed": text != present.document, "differences": differences(old, new)}


def apply(present: Present, text: str, confirm: set[str]) -> dict:
    """写入新文档，在 holding 内调用。放宽项没有全部在 confirm 里时不写。"""
    result = check(present, text)
    unconfirmed = [d["id"] for d in result["differences"] if d["widens"] and d["id"] not in confirm]
    if unconfirmed:
        message = "有放宽项没有确认：" + "、".join(unconfirmed)
        raise Refused("confirm_widening", message, differences=result["differences"], unconfirmed=unconfirmed)
    if not present.path:
        message = (
            f"未设置环境变量 {ENV}：服务已启用策略时，请使用服务的环境变量执行（容器内直接执行，直接部署时先载入 .env），"
            "或通过 set --file 指定策略文件；尚未启用时，请使用 set --file 生成文件、配置该变量指向此文件并重启服务"
        )
        raise Refused("not_configured", message)
    if result["changed"]:
        _write(present.path, text.encode("utf-8"))
    activated = result["changed"] and present.state == OFF
    return {
        "changed": result["changed"],
        "differences": result["differences"],
        "file": present.path,
        "activated": activated,
        "restart_required": activated,
    }


def _beside(path: str) -> str:
    # .prev 是本程序自己的文件：以它所在目录为界，是链接就不跟随。
    return os.path.dirname(os.path.abspath(path))


def previous(present: Present) -> str:
    """上一版的内容。"""
    raw = None
    if present.path:
        raw = secure_files.read(present.path + PREVIOUS, SIZE_LIMIT + 1, _beside(present.path))
    if raw is None:
        raise Refused("no_previous", "没有上一版策略")
    try:
        return decode(raw)
    except PolicyError as exc:
        raise Refused("policy_invalid", str(exc)) from exc


def freeze_target(text: str) -> list[str] | None:
    """all 返回 None；none 返回空表；否则是账套号清单。"""
    if text == "all":
        return None
    if text == "none":
        return []
    accounts = [item.strip() for item in text.split(",") if item.strip()]
    if not accounts or not all(_ACC.match(item) for item in accounts):
        raise Refused("bad_request", "冻结对象写 all、none 或逗号分隔的 3 位账套号")
    return accounts


def draft(present: Present, target: str, reason: str | None) -> str | None:
    """只改 freeze 段生成新文档（其余字符原样），不写文件。解除（none）而没有启用策略时返回 None。

    现有文件缺失或无效时不生成：那时写入已全部拒绝，在放行全部的底稿上冻结再解除会放开一切。"""
    accounts = freeze_target(target)
    if present.state == INVALID:
        message = "现有策略文件缺失或无效，写入已全部拒绝，不能在它上面冻结或解除；先回退（undo）或应用一份有效策略（set）："
        raise Refused("current_invalid", message + str(present.error))
    if present.state == OFF and accounts == []:
        return None
    base = present.document if present.document is not None else OPEN_DOCUMENT
    freeze = dict(json.loads(base).get("freeze") or {})
    changed = _freeze(freeze, accounts, (reason or "").strip())
    if not changed and present.document is not None:
        return present.document
    return _splice(base, "freeze", json.dumps(freeze, ensure_ascii=False, separators=(",", ":")))


def _space(text: str, at: int) -> int:
    while at < len(text) and text[at].isspace():
        at += 1
    return at


def _members(text: str) -> tuple[list[tuple[str, int, int, int]], int]:
    """顶层对象的（键, 键的位置, 值的起点, 值的终点）和右花括号的位置。text 已按解析器校验过。"""
    decoder, found = json.JSONDecoder(), []
    at = _space(text, _space(text, 0) + 1)
    while text[at] != "}":
        name, colon = decoder.raw_decode(text, at)
        start = _space(text, _space(text, colon) + 1)
        end = decoder.raw_decode(text, start)[1]
        found.append((name, at, start, end))
        at = _space(text, end)
        if text[at] == ",":
            at = _space(text, at + 1)
    return found, at


def _splice(text: str, key: str, value: str) -> str:
    """换掉顶层一个键的值；没有这个键时接在最后，缩进和换行照第一个键。与桥 JsonSplice 相同。"""
    members, close = _members(text)
    spans = [(start, end) for name, _at, start, end in members if name == key]
    for start, end in reversed(spans):
        text = text[:start] + value + text[end:]
    if spans:
        return text
    member = f'"{key}": {value}'
    if not members:
        return text[:close] + member + text[close:]
    first, last = members[0][1], members[-1][3]
    lead = text[len(text[:first].rstrip()) : first]
    return text[:last] + "," + lead + member + text[last:]


def _freeze(freeze: dict, accounts: list[str] | None, reason: str) -> bool:
    before = dict(freeze)
    if accounts is None:
        freeze["global"] = True
    elif accounts:
        listed = [item.strip() for item in freeze.get("accounts", [])]
        freeze["accounts"] = listed + [acc for acc in dict.fromkeys(accounts) if acc not in listed]
    else:
        if freeze.get("global"):
            freeze["global"] = False
        if freeze.get("accounts"):
            freeze["accounts"] = []
        freeze.pop("reason", None)
    if reason and accounts != []:
        freeze["reason"] = reason
    return freeze != before


def _valid(raw: bytes) -> bool:
    try:
        snapshot_of(decode(raw))
    except (PolicyError, Refused):
        return False
    return True


def _write(path: str, data: bytes) -> None:
    try:
        old = secure_files.read(path, SIZE_LIMIT + 1)
        # 现有内容缺失或无效时不动 .prev：它是最后一份有效的策略。
        if old is not None and _valid(old):
            mode = secure_files.mode_of(path) or 0o644
            access = secure_files.Access(mode & 0o666, keep=0o666, private=False)
            secure_files.write(path + PREVIOUS, old, access, _beside(path))
        secure_files.write(path, data, _ACCESS)
    except OSError as exc:
        raise _failure(exc) from exc
