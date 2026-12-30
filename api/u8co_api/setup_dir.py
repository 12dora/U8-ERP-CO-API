"""setup 写的目录：文件位置、属主和权限、.env 的读写。

容器部署（compose）时接口和事件服务以固定的非 root 账户运行，密钥类文件归它；.env、compose.yml 归目录的属主。
直接部署（native）时归 --owner 指定的账户，缺省是当前账户。内容没变的文件不重写。
"""

from __future__ import annotations

import os
import re
import stat
import sys
from dataclasses import dataclass

from u8co_api import secure_files
from u8co_api.private_file import exposed

# api/Dockerfile 和 events/Dockerfile 里的运行账户。
SERVICE_UID = 10001
COMPOSE, NATIVE = "compose", "native"
EVENTS_MOUNT = "/etc/u8co-events"
# .env 里不用加引号的值：Docker Compose、systemd 和 shell 读出来都和原文一样。
_PLAIN = re.compile(r"[\w.,:/@%+=\[\]-]*\Z")
_ESCAPED = re.compile(r'([\\"$`])')
_QUOTED = re.compile(r"""(?:'([^']*)'|"((?:[^"\\]|\\.)*)")\s*(#.*)?\Z""")
_TAIL_COMMENT = re.compile(r"\s#.*\Z")


class SetupError(Exception):
    """说明是给使用者看的中文，不含密钥和口令。"""


def euid() -> int:
    return os.geteuid() if hasattr(os, "geteuid") else -1


def service_uid(found: Layout) -> int | None:
    """服务账户。直接部署没给 --owner 时是当前账户；以 root 运行则认不出来，为 None。"""
    if found.runtime == COMPOSE:
        return SERVICE_UID
    if found.service:
        return found.service[0]
    return euid() or None


def _can_service_read(found: Layout, info: os.stat_result, private: bool) -> bool:
    uid = service_uid(found)
    if private:
        return uid in (None, info.st_uid) and bool(info.st_mode & stat.S_IRUSR)
    if uid is None:
        return True
    if info.st_uid == uid:
        return bool(info.st_mode & stat.S_IRUSR)
    gid = found.service[1] if found.service else (SERVICE_UID if found.runtime == COMPOSE else None)
    if gid is not None and info.st_gid == gid:
        return bool(info.st_mode & stat.S_IRGRP)
    return bool(info.st_mode & stat.S_IROTH)


def service_read_error(found: Layout, path: str, private: bool = True) -> str:
    """服务账户能否读取该文件；私密文件同时不得对其他账户开放。无问题时返回空串。"""
    if os.name == "nt" or not os.path.isfile(path):
        return ""
    inside = os.path.abspath(path).startswith(found.root.rstrip(os.sep) + os.sep)
    name = os.path.relpath(path, found.root) if inside else path
    with open(path, "rb") as handle:
        info, wide = os.fstat(handle.fileno()), exposed(handle.fileno())
    if not _can_service_read(found, info, private):
        how = "docker run 加 --user 0" if found.runtime == COMPOSE else "加 --owner 服务账户"
        return f"服务账户无法读取 {name}：请以 root 重新运行 setup（{how}）"
    return f"{name} 对其他账户开放，服务拒绝读取：应为 0400 或 0600" if private and wide else ""


@dataclass(frozen=True)
class Layout:
    root: str
    runtime: str
    # 运行服务的账户和使用者账户；None 为不改属主。
    service: tuple[int, int] | None = None
    user: tuple[int, int] | None = None

    def path(self, *parts: str) -> str:
        return os.path.join(self.root, *parts)

    @property
    def env(self) -> str:
        return self.path(".env")

    @property
    def compose(self) -> str:
        return self.path("compose.yml")

    @property
    def secret(self) -> str:
        return self.path("secrets", "bridge.secret")

    @property
    def keys(self) -> str:
        return self.path("keys", "u8co-keys.json")

    @property
    def events_config(self) -> str:
        return self.path("events", "config.json")

    def operator_name(self, acc: str) -> str:
        return f"operator-{acc}.json"

    def events_view(self, name: str) -> str:
        """events/ 下的文件在事件服务眼里的路径。"""
        return f"{EVENTS_MOUNT}/{name}" if self.runtime == COMPOSE else self.path("events", name)


def layout(root: str, runtime: str, owner: str = "") -> Layout:
    root = os.path.abspath(root)
    if runtime == COMPOSE:
        return _compose_layout(root)
    chosen = _account(owner) if owner else None
    if chosen and euid() != 0:
        raise SetupError("--owner 要用 root 运行")
    return Layout(root, NATIVE, service=chosen, user=chosen)


def _compose_layout(root: str) -> Layout:
    if euid() not in (0, SERVICE_UID, -1):
        raise SetupError("容器部署的文件要归服务账户，请以 root 运行（docker run 加 --user 0）")
    if euid() != 0:
        return Layout(root, COMPOSE)
    found = os.stat(root) if os.path.isdir(root) else None
    user = (found.st_uid, found.st_gid) if found else (0, 0)
    return Layout(root, COMPOSE, service=(SERVICE_UID, SERVICE_UID), user=user)


def _account(text: str) -> tuple[int, int]:
    name, _, group = text.partition(":")
    try:
        if name.isdigit():
            return int(name), int(group or name)
        import pwd

        found = pwd.getpwnam(name)
        return found.pw_uid, int(group) if group else found.pw_gid
    except (ImportError, KeyError, ValueError):
        raise SetupError(f"--owner 指定的账户不存在或格式无效: {text}") from None


def read_bytes(found: Layout, path: str) -> bytes | None:
    """部署用到的文件，没有时为 None。部署目录以内的链接不跟随：服务账户可能让它指向别的文件。"""
    inside = os.path.abspath(path).startswith(found.root.rstrip(os.sep) + os.sep)
    try:
        return secure_files.read(path, root=found.root if inside else "")
    except OSError as exc:
        raise SetupError(f"无法读取 {path}（{exc.strerror or exc}）") from None


def quote_env(value: str) -> str:
    """写进 .env 的值：有空格和特殊字符时加引号。"""
    if value.splitlines() not in ([], [value]):
        raise SetupError("写进 .env 的值里不能有换行")
    if _PLAIN.match(value):
        return value
    if "'" not in value:
        return f"'{value}'"
    return '"' + _ESCAPED.sub(r"\\\1", value) + '"'


def _value(raw: str) -> tuple[str, str]:
    """等号后面的部分 →（值, 行尾注释）。写法按 Docker Compose：注释前要有空白，引号里的 # 不是注释。"""
    quoted = _QUOTED.match(raw.strip())
    if quoted:
        single, double, comment = quoted.groups()
        return (re.sub(r'\\([\\"$`])', r"\1", double) if single is None else single), comment or ""
    tail = _TAIL_COMMENT.search(raw)
    return (raw[: tail.start()].strip(), tail.group().strip()) if tail else (raw.strip(), "")


def parse_env(text: str) -> dict[str, str]:
    """.env 的 名=值 行；# 开头的是注释，同名的以最后一行为准。"""
    found = {}
    for line in text.splitlines():
        name, sep, raw = line.partition("=")
        if sep and not name.strip().startswith("#"):
            found[name.strip()] = _value(raw)[0]
    return found


def decode_env(data: bytes | None) -> str:
    try:
        return (data or b"").decode("utf-8-sig")
    except UnicodeDecodeError:
        raise SetupError(".env 不是 UTF-8 文本") from None


def read_env(found: Layout) -> dict[str, str]:
    return parse_env(decode_env(read_bytes(found, found.env)))


def _assignment(line: str, name: str, value: str) -> str:
    """值没变、各处读出来也一样的行原样保留，否则重写；行尾注释移到上一行（systemd 会把它读进值里）。"""
    raw = line.partition("=")[2]
    same = {quote_env(value)}
    if "'" not in value:
        same.add(f"'{value}'")
    if not _ESCAPED.search(value):
        same.add(f'"{value}"')
    if line.rstrip() in {f"{name}={text}" for text in same}:
        return line
    comment, fresh = _value(raw)[1], f"{name}={quote_env(value)}"
    return f"{comment}\n{fresh}" if comment else fresh


def merge_env(text: str, values: dict[str, str | None]) -> str:
    """改写 values 里各项生效的（最后）一行、补上没有的；值为 None 时移除对应行；注释和其他行原样保留。"""
    lines = text.splitlines()
    remove = {name for name, value in values.items() if value is None}
    if remove:
        lines = [line for line in lines if not ("=" in line and line.partition("=")[0].strip() in remove)]
    last = {line.partition("=")[0].strip(): at for at, line in enumerate(lines) if "=" in line}
    for name, value in values.items():
        if value is None:
            continue
        if name in last:
            lines[last[name]] = _assignment(lines[last[name]], name, value)
        else:
            lines.append(f"{name}={quote_env(value)}")
    return "\n".join(lines) + "\n"


class Writer:
    """按目录约定写文件，记下实际改了哪些。部署目录以内的链接一概不跟随。"""

    def __init__(self, found: Layout) -> None:
        self.layout = found
        self.changed: list[str] = []

    def directory(self, path: str, mode: int, owner: tuple[int, int] | None) -> None:
        try:
            if path != self.layout.root:
                secure_files.make_directory(path, secure_files.Access(mode, owner), self.layout.root)
            elif not os.path.isdir(path):
                secure_files.make_directory(path, secure_files.Access(mode, owner))
        except OSError as exc:
            raise SetupError(f"目录写不进去: {path}（{exc.strerror}）。用 docker 运行时加 --user 0") from None

    def file(self, path: str, data: bytes, access: secure_files.Access) -> None:
        root = self.layout.root
        try:
            if secure_files.read(path, root=root) == data:
                secure_files.adjust(path, access, root)
                return
            secure_files.write(path, data, access, root)
        except OSError as exc:
            raise SetupError(f"文件写不进去: {path}（{exc.strerror}）。用 docker 运行时加 --user 0") from None
        self.changed.append(os.path.relpath(path, root))

    def own_tree(self, path: str, owner: tuple[int, int] | None) -> None:
        """别处写出的文件（密钥文件和它的锁文件）改属主；链接等不是单独普通文件的不动。"""
        if owner is None or not os.path.isdir(path):
            return
        try:
            skipped = secure_files.own_files(path, owner, self.layout.root)
        except OSError as exc:
            raise SetupError(f"目录改不了属主: {path}（{exc.strerror}）") from None
        for name in skipped:
            print(f"警告：{name} 不是单独的普通文件，没有改属主", file=sys.stderr)
