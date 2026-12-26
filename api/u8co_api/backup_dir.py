"""Linux 部署目录（u8co-api setup 生成）的备份收集和还原写入。管理范围见 managed_dir。"""

from __future__ import annotations

import os
import socket
from collections.abc import Mapping, Sequence
from datetime import datetime, timezone

from u8co_api import managed_dir, secure_files
from u8co_api.backup_file import API, LINUX, Backup, BackupError, Entry, Part, pack
from u8co_api.setup_dir import COMPOSE, Layout, SetupError, Writer, read_env
from u8co_api.setup_plan import program_version


def _settings(found: Layout) -> dict[str, str]:
    env = read_env(found)
    if not env:
        raise SetupError(f"{found.env} 不存在或是空的：这个目录不是 setup 生成的部署目录")
    return env


def _unavailable(
    found: Layout, env: Mapping[str, str], refs: list[managed_dir.Reference], files: list[str]
) -> list[str]:
    """还原时少不了却没法备份的文件。没在设置里写明的信任配置可以没有。"""
    root = ["compose.yml"] if found.runtime == COMPOSE and "compose.yml" not in files else []
    return root + [
        f"{one.label}={one.value}"
        for one in refs
        if one.rel not in files and (one.setting != "U8CO_TRUST_FILE" or env.get(one.setting))
    ]


def _content(read: managed_dir.Read, rel: str) -> bytes:
    data = read(rel)
    if data is None:
        raise SetupError(f"无法读取 {rel}")
    return data


def collect(found: Layout, lenient: bool = False) -> tuple[Backup, list[str]]:
    """（备份内容, 提示）。lenient 用于还原前备份现状：引用的文件缺失时只提示。"""
    env = _settings(found)
    refs = managed_dir.require_managed(found, env)
    scan = managed_dir.scan(found)
    warnings = [f"{rel} 是链接，没有备份" for rel in scan.links]
    warnings += [f"{rel} 不是配置文件，没有备份" for rel in scan.others]
    missing = _unavailable(found, env, refs, scan.files)
    if missing and not lenient:
        raise SetupError("需要的文件不存在，或是链接、不是配置文件，没有备份: " + "；".join(missing))
    warnings += [f"{item} 没有备份" for item in missing]
    named = managed_dir.settings_of(refs)
    read = managed_dir.reader(found)
    files = tuple(Entry(rel, _content(read, rel), named.get(rel, "")) for rel in scan.files)
    part = Part(API, program_version(), found.root, files, env)
    now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return Backup(now, socket.gethostname(), LINUX, (part,)), warnings


def save(
    found: Layout, path: str, password: str, access: secure_files.Access | None = None, lenient: bool = False
) -> list[str]:
    """收集并写备份文件；返回提示。access 给出时是部署目录里的文件，其中的链接不跟随。"""
    backup, warnings = collect(found, lenient)
    data = pack(backup, password)
    try:
        secure_files.write(path, data, access, found.root if access else "")
    except OSError as exc:
        raise BackupError(f"备份写不进去: {path}（{exc.strerror or exc}）") from None
    return warnings


def save_present(found: Layout, password: str) -> str:
    """还原前把现有配置存到部署目录的 backup/；还没有配置时返回空串。"""
    if not read_env(found):
        return ""
    Writer(found).directory(found.path("backup"), 0o700, found.user)
    name = datetime.now(timezone.utc).strftime("before-restore-%Y%m%d-%H%M%S.u8co-backup")
    path = found.path("backup", name)
    for warning in save(found, path, password, secure_files.Access(0o600, found.user), lenient=True):
        print(f"警告：{warning}")
    return path


def _create_directories(writer: Writer, paths: Sequence[str]) -> None:
    """只建还没有的目录；已有的在文件换好之后才调整，失败时没有目录属性要放回。"""
    found = writer.layout
    wanted = {path: (mode, owner) for path, mode, owner in managed_dir.directories(found)}
    for rel in paths:
        parts = rel.split("/")
        private = (0o700, found.service) if parts[0] == "keys" else (0o755, found.user)
        for depth in range(1, len(parts)):
            wanted.setdefault(found.path(*parts[:depth]), private)
    for path, (mode, owner) in sorted(wanted.items()):
        if path != found.root and os.path.islink(path):
            raise SetupError(f"是链接，不写: {path}")
        if not os.path.isdir(path):
            writer.directory(path, mode, owner)


def _standard_directories(writer: Writer) -> None:
    for path, mode, owner in managed_dir.directories(writer.layout):
        try:
            writer.directory(path, mode, owner)
        except SetupError as exc:
            print(f"警告：文件已还原，但目录属主和权限未设置成功: {exc}")


def apply(
    found: Layout, files: Mapping[str, bytes], settings: Mapping[str, str], removed: Sequence[str] = ()
) -> list[str]:
    """写入 files、删掉 removed，settings 是（相对路径 → 引用它的设置）。

    任何一步失败都把原来的文件（内容、属主和权限）逐个换回。返回有变化的文件。"""
    writer = Writer(found)
    targets = {rel: found.path(*rel.split("/")) for rel in sorted(files)}
    try:
        _create_directories(writer, list(files))
        changed = [rel for rel, path in targets.items() if secure_files.read(path, root=found.root) != files[rel]]
        # 内容没变的也换上：属主和权限随换回一起复原。
        items = [(found.path(*rel.split("/")), None, secure_files.Access()) for rel in removed]
        items += [
            (path, files[rel], managed_dir.access(found, rel, settings)) for rel, path in targets.items()
        ]
        with secure_files.replacing(items, found.root) as left:
            pass
    except secure_files.NotRestored as exc:
        raise SetupError(f"还原失败: {exc}") from None
    except (OSError, SetupError) as exc:
        raise SetupError(f"还原失败，已恢复原文件: {exc}") from None
    _standard_directories(writer)
    for path in left:
        print(f"警告：旧文件没能删除，请手工删除: {path}")
    return changed + [f"删除 {rel}" for rel in removed]
