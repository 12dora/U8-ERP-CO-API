"""命令和服务共用的受管 JSON 文件（调用方密钥、OIDC 信任配置）的写入和重读规则。

写：进程间加锁，写临时文件后原子替换，超过大小上限的内容不写。
读：Watch 让服务最多每秒核对一次文件，新内容无效时沿用上一份有效内容并报 degraded。Linux、Windows 都可用。
"""

from __future__ import annotations

import json
import logging
import os
import threading
import time
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from functools import partial

from u8co_api import secure_files
from u8co_api.private_file import NO_FOREIGN_WRITE, exposed

FILE_LIMIT = 1024 * 1024
LOCK_WAIT = 10.0
RELOAD_SECONDS = 1.0
OK = "ok"
DEGRADED = "degraded"
# 新文件只给属主读写；已有的保留它的读权限（例如服务用户按属组读取）。Windows 上沿用目录或原文件的 ACL。
_ACCESS = secure_files.Access(0o600, keep=0o644, private=False)


class StoreError(Exception):
    """受管文件或命令参数有问题。code、field、detail 供命令的 --json 输出使用。"""

    def __init__(self, message: str, code: str = "invalid", field: str = "", detail: dict | None = None) -> None:
        super().__init__(message)
        self.code = code
        self.field = field
        self.detail = detail


@dataclass(frozen=True)
class ManagedFile:
    """一类受管文件。load(path, create) 读出校验过的内容，check(内容) 校验改后的内容，失败抛 error。"""

    label: str
    error: type[StoreError]
    load: Callable[[str, bool], object]
    check: Callable[[object], object]
    remedy: str
    verify: str


@contextmanager
def edit_file(kind: ManagedFile, path: str, create: bool = False, warnings: list[str] | None = None) -> Iterator:
    """加锁读出内容，正常离开时校验并写回；中途抛异常则不写。
    抛 kind.error 表示文件没有改；文件已经替换、但之后的步骤不完整时不抛错，说明追加到 warnings。"""
    with _locked(kind, path) as real:
        document = kind.load(real, create)
        yield document
        kind.check(document)
        warning = _save(kind, real, document)
        if warning and warnings is not None:
            warnings.append(warning)


def _save(kind: ManagedFile, path: str, document: object) -> str:
    try:
        content = (json.dumps(document, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    except UnicodeEncodeError:
        raise kind.error("内容里有不能按 UTF-8 保存的字符，未写入；检查终端的编码") from None
    if len(content) > FILE_LIMIT:
        raise kind.error(f"写入后{kind.label}会超过 1 MiB，未写入；{kind.remedy}", "file_error")
    try:
        unsynced = secure_files.write(path, content, _ACCESS, check=partial(_refuse_foreign_write, kind))
    except OSError as exc:
        raise kind.error(f"{kind.label}写不进去: {exc.strerror or type(exc).__name__}", "file_error") from None
    if not unsynced:
        return ""
    return f"{kind.label}已写入，但目录没有同步到磁盘（{unsynced}）：断电后可能回到旧内容，检查磁盘后用 {kind.verify} 核对"


@contextmanager
def _locked(kind: ManagedFile, path: str) -> Iterator[str]:
    """加锁，给出链接解开后的实际路径（经链接和直接访问的命令用同一把锁）。"""
    try:
        real = secure_files.resolve(path)
        handle = secure_files.acquire(real, LOCK_WAIT)
    except secure_files.Busy:
        raise kind.error(f"另一个命令正在修改{kind.label}，稍后重试", "locked") from None
    except OSError as exc:
        raise kind.error(f"无法打开锁文件: {exc.strerror or type(exc).__name__}", "file_error") from None
    try:
        yield real
    finally:
        secure_files.release(handle)


def _refuse_foreign_write(kind: ManagedFile, fd: int) -> None:
    # Windows 上新文件继承目录的 ACL：别的账户能改的内容不能替换进去，否则命令报成功而停用、删除不可靠。
    if exposed(fd, NO_FOREIGN_WRITE):
        message = f"新文件会对其他账户可写（继承自目录），未写入；先收紧{kind.label}所在目录的 ACL"
        raise kind.error(message, "file_error")


class Watch:
    """服务重读受管文件的节奏和状态。reload() 读到新内容时换用，内容无效时抛 StoreError。"""

    def __init__(self, name: str, reload: Callable[[], None], clock: Callable[[], float]) -> None:
        self._name = name
        self._reload = reload
        self._clock = clock
        self._lock = threading.Lock()
        self._checked = clock()
        self._degraded = False

    def refresh(self) -> None:
        # 另一个线程（或本线程的外层调用）正在核对时直接用现有内容，不排队。
        if self._clock() - self._checked < RELOAD_SECONDS or not self._lock.acquire(blocking=False):
            return
        try:
            self._run()
        finally:
            self._checked = self._clock()
            self._lock.release()

    def state(self) -> str:
        self.refresh()
        return DEGRADED if self._degraded else OK

    def _run(self) -> None:
        log = logging.getLogger("u8co.api")
        try:
            self._reload()
        except StoreError as exc:
            if not self._degraded:
                log.warning("%s 的新内容无效，继续使用上一份: %s", self._name, exc)
            self._degraded = True
            return
        if self._degraded:
            log.info("%s 已恢复有效", self._name)
        self._degraded = False
