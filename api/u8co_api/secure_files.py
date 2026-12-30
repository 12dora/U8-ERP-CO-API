"""以管理员或 root 身份写文件、建目录、改属主和权限、加锁的唯一实现（打开目录和跟随链接的规则在 secure_folder）。

POSIX 上只操作打开着的目录和文件描述符：逐级打开目录；链接只在只有 root 和当前账户能建时才跟随，部署目录（root 参数）
以内一概不跟随；新内容先写进只有自己能进的暂存目录，改好属主和权限后改名换上；原文件权限更严时保留。
Windows 上按路径操作：私密文件的访问权限用 icacls 收紧，其他文件沿用原文件或所在目录的 ACL。
"""

from __future__ import annotations

import errno
import os
import secrets
import stat
import subprocess
import sys
import time
from collections.abc import Callable, Iterator, Sequence
from contextlib import contextmanager, suppress
from dataclasses import dataclass

from u8co_api.secure_folder import DIRECTORY, POSIX, Folder, UnsafePath, open_parent, opened

STAGE_PREFIX = ".u8co-stage-"
LOCK_SUFFIX = ".lock"
# Windows 上目标文件正被读取时替换会失败，重试这么久（秒）。
_REPLACE_WAIT = 3.0
_PAUSE = 0.05
_NONBLOCK = getattr(os, "O_NONBLOCK", 0)

if os.name == "nt":
    import msvcrt

    def _try_lock(handle: int) -> None:
        os.lseek(handle, 0, os.SEEK_SET)
        msvcrt.locking(handle, msvcrt.LK_NBLCK, 1)

else:
    import fcntl

    def _try_lock(handle: int) -> None:
        fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)


class Busy(OSError):
    """另一个进程占着锁。"""


class NotRestored(OSError):
    """整组替换中途失败，原文件又没能全部换回。"""


@dataclass(frozen=True)
class Access:
    """写出的文件或目录的权限和属主。

    mode 用于新建的；已有的保留它的权限，但不超过 keep（缺省同 mode），属主至少可读。
    owner 为 None 时沿用原文件的属主；新文件给所在目录的属主，当前用户改不了属主时留给当前用户。
    private、read_accounts 只用于 Windows；private 为假时 ACL 与直接在目标目录里新建的一样。
    """

    mode: int = 0o600
    owner: tuple[int, int] | None = None
    keep: int | None = None
    private: bool = True
    read_accounts: tuple[str, ...] = ()


def resolve(path: str, root: str = "") -> str:
    """链接解开后的实际路径；有不许跟随的链接时抛 UnsafePath。"""
    with opened(path, root) as (folder, name):
        return folder.path_of(name)


def _plain_file(info: os.stat_result, path: str) -> None:
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise UnsafePath("不是单独的普通文件", path)


def read(path: str, limit: int = -1, root: str = "") -> bytes | None:
    """文件内容；文件或目录不存在时为 None。只读单独的普通文件。"""
    try:
        with opened(path, root) as (folder, name):
            fd = folder.open(name, os.O_RDONLY | _NONBLOCK)
            with os.fdopen(fd, "rb") as handle:
                _plain_file(os.fstat(handle.fileno()), folder.path_of(name))
                return handle.read(limit)
    except FileNotFoundError:
        return None


def mode_of(path: str) -> int | None:
    """现有文件的权限位；没有这个文件时为 None。"""
    try:
        with opened(path) as (folder, name):
            info = folder.stat(name)
    except FileNotFoundError:
        return None
    return None if info is None else stat.S_IMODE(info.st_mode)


def _set_owner(fd: int, owner: tuple[int, int] | None, old: os.stat_result | None, folder: Folder) -> None:
    """属主规则见 Access.owner；old 是原文件，新文件为 None。只改打开着的对象。"""
    like = old if old is not None else folder.info()
    wanted = owner or (like.st_uid, like.st_gid)
    actual = os.fstat(fd)
    if wanted == (actual.st_uid, actual.st_gid):
        return
    try:
        os.fchown(fd, *wanted)
    except PermissionError:
        if owner is not None:
            raise PermissionError(errno.EPERM, "改不了属主，请用 root 执行") from None
        # 只差属组时沿用现状；换掉别人的文件会让它的属主（服务）读不到，不写。
        if old is not None and wanted[0] != actual.st_uid:
            raise PermissionError(errno.EPERM, "原文件属于另一个用户，请用它的属主或 root 执行") from None


def _set_access(fd: int, access: Access, old: os.stat_result | None, folder: Folder) -> None:
    if not POSIX:
        return
    _set_owner(fd, access.owner, old, folder)
    mode = access.mode
    if old is not None:
        keep = access.mode if access.keep is None else access.keep
        floor = 0o700 if stat.S_ISDIR(old.st_mode) else 0o400
        mode = stat.S_IMODE(old.st_mode) & keep | floor
    if stat.S_IMODE(os.fstat(fd).st_mode) != mode:
        os.fchmod(fd, mode)


class _Staged:
    """暂存目录里写好的一份新内容：swap 换上，restore 换回原文件，close 清掉暂存目录。"""

    def __init__(self, folder: Folder, name: str, access: Access) -> None:
        self.folder, self.name, self.access = folder, name, access
        self.stage_name, self.stage = _private_folder(folder, access)
        self.had = self.done = False
        self.removal = False

    @property
    def path(self) -> str:
        return self.folder.path_of(self.name)

    def fill(self, data: bytes, check: Callable[[int], None] | None) -> None:
        fd = self.stage.open("new", os.O_WRONLY | os.O_CREAT | os.O_EXCL)
        with os.fdopen(fd, "wb") as out:
            if self.access.private and sys.platform == "win32":
                _win_restrict(self.stage.path_of("new"), self.access.read_accounts)
            _set_access(out.fileno(), self.access, self.folder.stat(self.name), self.folder)
            if check is not None:
                check(out.fileno())
            out.write(data)
            out.flush()
            os.fsync(out.fileno())

    def publish(self) -> None:
        """原子换上。"""
        keep_acl = sys.platform == "win32" and not self.access.private and self.folder.stat(self.name) is not None
        deadline = time.monotonic() + _REPLACE_WAIT
        while True:
            try:
                if keep_acl:
                    _win_replace(self.stage.path_of("new"), self.path)
                else:
                    self.stage.move("new", self.folder, self.name)
                return
            except PermissionError:
                if sys.platform != "win32" or time.monotonic() >= deadline:
                    raise
                time.sleep(_PAUSE)

    def swap(self) -> None:
        """原文件移进暂存目录留着换回（属主和权限随文件走），再换上新的；removal 时只移走。"""
        if self.folder.stat(self.name) is not None:
            self.folder.move(self.name, self.stage, "old")
            self.had = True
        if not self.removal:
            self.stage.move("new", self.folder, self.name)
            self.done = True

    def restore(self) -> None:
        if self.had:
            self.stage.move("old", self.folder, self.name)
        elif self.done:
            self.folder.unlink(self.name)

    def discard_old(self) -> str:
        """删掉留下的原文件；删不掉时返回它的路径。"""
        if not self.had:
            return ""
        try:
            self.stage.unlink("old")
        except OSError:
            return self.stage.path_of("old")
        return ""

    def close(self) -> None:
        try:
            if self.stage.stat("new") is not None:
                self.stage.unlink("new")
            self.stage.close()
            # 里面还留着原文件时删不掉，正好保留。
            self.folder.rmdir(self.stage_name)
        except OSError:
            pass
        finally:
            self.stage.close()
            self.folder.close()


def _private_folder(folder: Folder, access: Access) -> tuple[str, Folder]:
    name = STAGE_PREFIX + secrets.token_hex(8)
    # Windows 上 0700 会给目录一份不继承的 ACL，里面的文件换上后别的账户（服务）读不到：不私密的文件不用它。
    folder.mkdir(name, 0o700 if POSIX or access.private else 0o777)
    stage = folder.child(name)
    try:
        if POSIX:
            # 建好到打开之间可能被目录的属主换成别的目录。
            info = stage.info()
            if info.st_uid != os.geteuid() or info.st_mode & 0o077:
                raise UnsafePath("暂存目录已被替换", stage.path)
        if access.private and sys.platform == "win32":
            _win_restrict(stage.path, access.read_accounts, inherit=True)
    except BaseException:
        stage.close()
        folder.rmdir(name)
        raise
    return name, stage


def _prepare(path: str, data: bytes | None, access: Access, root: str, check: Callable[[int], None] | None) -> _Staged:
    with opened(path, root) as (folder, name):
        old = folder.stat(name)
        if old is not None and stat.S_ISDIR(old.st_mode):
            raise IsADirectoryError(errno.EISDIR, "输出路径是目录", folder.path_of(name))
        # 目录句柄交给 _Staged，离开 opened 后仍要用。
        kept = Folder(folder.path, None if folder.fd is None else os.dup(folder.fd))
    try:
        staged = _Staged(kept, name, access)
    except BaseException:
        kept.close()
        raise
    try:
        if data is None:
            staged.removal = True
        else:
            staged.fill(data, check)
    except BaseException:
        staged.close()
        raise
    return staged


def _sync(folder: Folder) -> None:
    # 断电后不退回旧文件。Windows 不能打开目录，由文件系统日志保证。
    if folder.fd is None:
        return
    handle = os.open(".", os.O_RDONLY | DIRECTORY, dir_fd=folder.fd)
    try:
        os.fsync(handle)
    finally:
        os.close(handle)


def write(
    path: str, data: bytes, access: Access | None = None, root: str = "", check: Callable[[int], None] | None = None
) -> str:
    """原子地新建或替换一个文件；抛异常时原文件不变。check 在换上前核对打开着的新文件。

    返回非空：文件已经换上，但目录没有同步到磁盘的原因。"""
    staged = _prepare(path, data, access or Access(), root, check)
    try:
        staged.publish()
        try:
            _sync(staged.folder)
        except OSError as exc:
            return exc.strerror or type(exc).__name__
        return ""
    finally:
        staged.close()


@contextmanager
def create_exclusive(path: str, access: Access | None = None, root: str = "") -> Iterator[Callable[[bytes], None]]:
    """原子独占创建新文件（O_EXCL），设好属主和权限；块内未写入或抛异常时删除空文件。"""
    wanted = access or Access()
    with opened(path, root) as (folder, name):
        fd, committed = folder.open(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), False
        try:
            if wanted.private and sys.platform == "win32":
                _win_restrict(folder.path_of(name), wanted.read_accounts)
            _set_access(fd, wanted, None, folder)

            def commit(data: bytes) -> None:
                nonlocal fd, committed
                handle, fd = fd, -1
                with os.fdopen(handle, "wb") as out:
                    out.write(data)
                    out.flush()
                    os.fsync(out.fileno())
                committed = True

            yield commit
        finally:
            if fd >= 0:
                os.close(fd)
            if not committed:
                with suppress(OSError):
                    folder.unlink(name)
        with suppress(OSError):
            _sync(folder)


def _restore(staged: Sequence[_Staged]) -> None:
    failed = []
    for item in reversed(staged):
        try:
            item.restore()
        except OSError:
            failed.append(item.stage.path_of("old") if item.had else item.path)
    if failed:
        raise NotRestored("未能全部还原原文件，请核对以下文件: " + ", ".join(failed))


@contextmanager
def replacing(items: Sequence[tuple[str, bytes | None, Access]], root: str = "") -> Iterator[list[str]]:
    """一组文件一起换上（内容为 None 的删掉）；块内或换上途中抛异常时逐个换回原来的。

    给出的列表在正常离开后装着删不掉的原文件备份路径。"""
    staged: list[_Staged] = []
    left: list[str] = []
    try:
        for path, data, access in items:
            staged.append(_prepare(path, data, access, root, None))
        try:
            for item in staged:
                item.swap()
            yield left
        except BaseException:
            _restore(staged)
            raise
        left.extend(path for path in (item.discard_old() for item in staged) if path)
    finally:
        for item in staged:
            item.close()


def publish(temp: str, target: str) -> None:
    """同一目录里写好的临时文件改名换上（服务自己的文件，不改属主和权限）。"""
    os.replace(temp, target)


@contextmanager
def _existing(path: str, root: str, directory: bool = False) -> Iterator[tuple[int, os.stat_result, Folder]]:
    with opened(path, root) as (folder, name):
        flags = os.O_RDONLY | (DIRECTORY if directory else _NONBLOCK)
        fd = folder.open(name, flags)
        try:
            info = os.fstat(fd)
            if not directory:
                _plain_file(info, folder.path_of(name))
            yield fd, info, folder
        finally:
            os.close(fd)


def adjust(path: str, access: Access, root: str = "") -> None:
    """已有文件的属主和权限。"""
    if POSIX:
        with _existing(path, root) as (fd, info, folder):
            _set_access(fd, access, info, folder)


def _make_parents(path: str, root: str) -> None:
    if os.path.isdir(path):
        return
    _make_parents(os.path.dirname(path), root)
    with opened(path, root) as (folder, name):
        if folder.stat(name) is None:
            folder.mkdir(name, 0o755)


def make_directory(path: str, access: Access, root: str = "") -> None:
    """建目录并设属主和权限；已有的目录权限更严时保留。"""
    path = os.path.abspath(path)
    _make_parents(os.path.dirname(path), root)
    with opened(path, root) as (folder, name):
        created = folder.stat(name) is None
        if created:
            folder.mkdir(name, 0o700)
    if POSIX:
        with _existing(path, root, directory=True) as (fd, info, folder):
            _set_access(fd, access, None if created else info, folder)


def own_files(path: str, owner: tuple[int, int], root: str = "") -> list[str]:
    """目录下各文件改属主；返回不是单独普通文件而没有改的名字。"""
    skipped: list[str] = []
    with _existing(path, root, directory=True) as (handle, _info, parent):
        inner = Folder(parent.path_of(os.path.basename(path)), handle)
        for name in sorted(os.listdir(handle)):
            info = inner.stat(name)
            if info is None or name.startswith(STAGE_PREFIX):
                continue
            if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                skipped.append(inner.path_of(name))
                continue
            fd = inner.open(name, os.O_RDONLY | _NONBLOCK)
            try:
                _plain_file(os.fstat(fd), inner.path_of(name))
                _set_owner(fd, owner, info, inner)
            finally:
                os.close(fd)
    return skipped


def acquire(path: str, wait: float) -> int:
    """取 path + ".lock" 上的进程间独占锁，返回要交给 release 的句柄；超时抛 Busy。

    锁文件留在原处：进程退出时系统自动解锁，删除它反而会让两个进程各锁各的。"""
    path = os.path.abspath(path)
    folder = open_parent(path, "")
    try:
        name = os.path.basename(path) + LOCK_SUFFIX
        handle = folder.open(name, os.O_RDWR | os.O_CREAT | _NONBLOCK)
        try:
            info = os.fstat(handle)
            if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                raise UnsafePath(f"锁文件不是单独的普通文件，删除 {folder.path_of(name)} 后重试", folder.path_of(name))
            if POSIX:
                _set_owner(handle, None, folder.stat(os.path.basename(path)), folder)
            _wait_lock(handle, wait)
        except BaseException:
            os.close(handle)
            raise
    finally:
        folder.close()
    return handle


def _wait_lock(handle: int, wait: float) -> None:
    deadline = time.monotonic() + wait
    while True:
        try:
            _try_lock(handle)
            return
        except OSError:
            if time.monotonic() >= deadline:
                raise Busy(errno.EAGAIN, "另一个命令正在修改") from None
            time.sleep(_PAUSE)


def release(handle: int) -> None:
    os.close(handle)


def win_grants(admin: bool, user_sid: str, read_accounts: Sequence[str], inherit: bool = False) -> list[str]:
    """icacls /grant:r 的各项。管理员身份运行时不单独授给个人账户：服务会把它当成别的账户而拒绝使用文件。
    inherit 用于目录：其中新建的文件继承同样的授权。"""
    full = ["*S-1-5-18", "*S-1-5-32-544"]
    if not admin and user_sid not in ("S-1-5-18", "S-1-5-32-544"):
        full.append(f"*{user_sid}")
    spread = "(OI)(CI)" if inherit else ""
    return [f"{who}:{spread}(F)" for who in full] + [f"{who}:{spread}(R)" for who in read_accounts]


def _win_restrict(path: str, read_accounts: Sequence[str], inherit: bool = False) -> None:
    import ctypes

    from u8co_api.private_file import _win_process_sid

    admin = bool(ctypes.windll.shell32.IsUserAnAdmin())
    grants = win_grants(admin, _win_process_sid(), read_accounts, inherit)
    icacls = os.path.join(os.environ.get("SystemRoot") or "C:\\Windows", "System32", "icacls.exe")
    done = subprocess.run([icacls, path, "/inheritance:r", "/grant:r", *grants], capture_output=True, check=False)
    if done.returncode != 0:
        raise OSError(f"icacls 设置权限失败（退出码 {done.returncode}），核对账户名")


def _win_replace(temp: str, target: str) -> None:
    # ReplaceFileW 保留被替换文件的访问权限。
    import ctypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    if not kernel.ReplaceFileW(target, temp, None, 0, None, None):
        raise ctypes.WinError(ctypes.get_last_error())
