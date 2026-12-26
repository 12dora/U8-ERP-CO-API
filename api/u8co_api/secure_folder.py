"""打开着的目录和链接的跟随规则：secure_files 的底层，别的模块不直接用。"""

from __future__ import annotations

import errno
import os
import stat
from collections.abc import Iterator
from contextlib import contextmanager

POSIX = os.name == "posix"
NOFOLLOW = getattr(os, "O_NOFOLLOW", 0)
DIRECTORY = getattr(os, "O_DIRECTORY", 0)
_BINARY = getattr(os, "O_BINARY", 0)
_LINK_HOPS = 32
# 只为逐级打开下一层：O_PATH 不要求目录可读。
_SEARCH = getattr(os, "O_PATH", os.O_RDONLY) | DIRECTORY


class UnsafePath(OSError):
    """路径里有不能跟随的链接，或对象不是单独的普通文件。"""

    def __init__(self, reason: str, path: str) -> None:
        super().__init__(errno.ELOOP, reason, path)


class Folder:
    """打开着的目录；Windows 上没有目录描述符，fd 为 None，按路径操作。"""

    def __init__(self, path: str, fd: int | None) -> None:
        self.path = path
        self.fd = fd

    def path_of(self, name: str) -> str:
        return os.path.join(self.path, name)

    def _ref(self, name: str) -> str:
        return name if self.fd is not None else self.path_of(name)

    def info(self) -> os.stat_result:
        return os.fstat(self.fd) if self.fd is not None else os.stat(self.path)

    def stat(self, name: str) -> os.stat_result | None:
        try:
            return os.stat(self._ref(name), dir_fd=self.fd, follow_symlinks=False)
        except FileNotFoundError:
            return None

    def is_link(self, name: str) -> bool:
        info = self.stat(name)
        if info is None:
            return False
        return stat.S_ISLNK(info.st_mode) or (not POSIX and os.path.isjunction(self.path_of(name)))

    def target(self, name: str, strict: bool) -> str:
        """链接指向哪里；不许跟随时抛 UnsafePath。"""
        if strict or (POSIX and not trusted_link(self.info(), self.stat(name))):
            raise UnsafePath("是链接，不跟随", self.path_of(name))
        return os.readlink(self._ref(name), dir_fd=self.fd)

    def open(self, name: str, flags: int, mode: int = 0o600) -> int:
        """不跟随末级链接。"""
        if self.is_link(name):
            raise UnsafePath("是链接，不跟随", self.path_of(name))
        return os.open(self._ref(name), flags | NOFOLLOW | _BINARY, mode, dir_fd=self.fd)

    def child(self, name: str) -> Folder:
        path = os.path.normpath(self.path_of(name))
        if self.is_link(name):
            raise UnsafePath("是链接，不跟随", path)
        if self.fd is None:
            if not os.path.isdir(path):
                raise FileNotFoundError(errno.ENOENT, "目录不存在", path)
            return Folder(path, None)
        return Folder(path, os.open(name, _SEARCH | NOFOLLOW, dir_fd=self.fd))

    def mkdir(self, name: str, mode: int) -> None:
        os.mkdir(self._ref(name), mode, dir_fd=self.fd)

    def move(self, name: str, into: Folder, new: str) -> None:
        os.replace(self._ref(name), into._ref(new), src_dir_fd=self.fd, dst_dir_fd=into.fd)

    def unlink(self, name: str) -> None:
        os.unlink(self._ref(name), dir_fd=self.fd)

    def rmdir(self, name: str) -> None:
        os.rmdir(self._ref(name), dir_fd=self.fd)

    def close(self) -> None:
        if self.fd is not None:
            os.close(self.fd)
            self.fd = None


def trusted_link(parent: os.stat_result, link: os.stat_result) -> bool:
    """链接只有 root 或当前账户能建、能换时才跟随。"""
    ours = (0, os.geteuid())
    if link.st_uid not in ours or parent.st_uid not in ours:
        return False
    if parent.st_mode & stat.S_ISVTX:
        return True
    group_writes = parent.st_mode & 0o020 and parent.st_gid not in (0, os.getegid())
    return not (parent.st_mode & 0o002 or group_writes)


def _parts(path: str) -> list[str]:
    return [item for item in path.split(os.sep) if item not in ("", ".")]


def open_folder(path: str) -> Folder:
    """打开管理员指定的目录：途中的链接按 trusted_link 跟随。"""
    if not POSIX:
        if not os.path.isdir(path):
            raise FileNotFoundError(errno.ENOENT, "目录不存在", path)
        return Folder(path, None)
    folder, parts, hops = Folder(os.sep, os.open(os.sep, _SEARCH)), _parts(path), 0
    try:
        while parts:
            name = parts.pop(0)
            if not folder.is_link(name):
                folder, old = folder.child(name), folder
                old.close()
                continue
            target, hops = folder.target(name, strict=False), hops + 1
            if hops > _LINK_HOPS:
                raise UnsafePath("链接层数过多", path)
            if os.path.isabs(target):
                folder.close()
                folder = Folder(os.sep, os.open(os.sep, _SEARCH))
            parts = _parts(target) + parts
    except BaseException:
        folder.close()
        raise
    return folder


def open_parent(path: str, root: str) -> Folder:
    """path 所在的目录。root 非空时 path 要在它之下，root 以内的链接一概不跟随。"""
    parent = os.path.dirname(path)
    if not root:
        return open_folder(parent)
    base = os.path.abspath(root)
    inside = os.path.relpath(parent, base)
    if inside.split(os.sep)[0] == os.pardir:
        raise UnsafePath("不在部署目录里", path)
    folder = open_folder(base)
    try:
        for name in _parts(inside):
            folder, old = folder.child(name), folder
            old.close()
    except BaseException:
        folder.close()
        raise
    return folder


@contextmanager
def opened(path: str, root: str = "") -> Iterator[tuple[Folder, str]]:
    """（目录, 文件名）。末级是链接时按同一规则跟随。"""
    path = os.path.abspath(path)
    for _ in range(_LINK_HOPS):
        folder = open_parent(path, root)
        name = os.path.basename(path)
        try:
            if not folder.is_link(name):
                yield folder, name
                return
            path = os.path.normpath(os.path.join(folder.path, folder.target(name, strict=bool(root))))
        finally:
            folder.close()
    raise UnsafePath("链接层数过多", path)
