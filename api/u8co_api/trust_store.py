"""OIDC 信任项的运行时读取和文件修改。解析和校验在 trust，加锁、原子替换和重读节奏在 file_store。

服务最多每秒核对一次信任配置文件，内容变了就换用，不必重启；新内容无效（含与调用方密钥同名、读过之后文件被删除）时
沿用上一份并报 degraded。U8CO_OIDC_* 定义的项启动后不变。
"""

from __future__ import annotations

import logging
import os
import time
from collections.abc import Callable
from contextlib import AbstractContextManager

from u8co_api.caller_keys_file import KeyEntry, KeyFileError, publish_names, refuse_shared_names
from u8co_api.file_store import OK, ManagedFile, Watch, edit_file
from u8co_api.jwks import KeySource
from u8co_api.trust import (
    SOURCE_ENV,
    TrustEntry,
    TrustError,
    check_entry,
    check_unique,
    enabled,
    parse_rows,
    read_trust_file,
)


def _no_keys() -> tuple[KeyEntry, ...]:
    return ()


def check_rows(rows: list, fixed: tuple[TrustEntry, ...]) -> tuple[TrustEntry, ...]:
    """文件各项加上环境变量定义的项（fixed），整体校验。"""
    found = (*(check_entry(row) for row in rows), *fixed)
    check_unique(found)
    return found


def refuse_key_names(entries: tuple[TrustEntry, ...], keys: tuple[KeyEntry, ...]) -> None:
    try:
        refuse_shared_names(keys, _names_of(entries))
    except KeyFileError as exc:
        raise TrustError(str(exc), field="name") from None


def _names_of(entries: tuple[TrustEntry, ...]) -> frozenset[str]:
    return frozenset(entry.name for entry in entries)


def _changed_sources(old: tuple[TrustEntry, ...], new: tuple[TrustEntry, ...]) -> tuple[KeySource, ...]:
    """启用的项里停用、删除、新增、重新启用或改过内容的那些的公钥来源。"""
    before, after = enabled(old), enabled(new)
    changed = [entry for entry in before if entry not in after] + [entry for entry in after if entry not in before]
    return tuple(entry.key_source for entry in changed)


class TrustStore:
    """path 为空时信任项固定为 initial；否则 initial 里只取环境变量定义的项，其余从文件读。"""

    def __init__(self, path: str, initial: tuple[TrustEntry, ...], *, clock=time.monotonic) -> None:
        self._path = path
        self._keys: Callable[[], tuple[KeyEntry, ...]] = _no_keys
        self._retire: Callable[[tuple[KeySource, ...]], None] | None = None
        self._fixed = tuple(entry for entry in initial if entry.source == SOURCE_ENV) if path else initial
        self._entries = initial
        self._content: bytes | None = None
        self._watch = Watch("U8CO_TRUST_FILE", self._reload, clock)
        try:
            self._reload()
        except TrustError as exc:
            raise SystemExit(f"U8CO_TRUST_FILE: {exc}") from None

    def use_keys(self, keys: Callable[[], tuple[KeyEntry, ...]]) -> None:
        """重读时拒绝与调用方密钥同名的项。启动时的核对由密钥一侧做。"""
        self._keys = keys

    def use_retire(self, retire: Callable[[tuple[KeySource, ...]], None]) -> None:
        """换用新内容后，有变化的项的公钥来源交给 retire 丢掉缓存。"""
        self._retire = retire

    def entries(self) -> tuple[TrustEntry, ...]:
        """当前接受令牌的项（不含停用的）。"""
        self._watch.refresh()
        return enabled(self._entries)

    def names(self) -> frozenset[str]:
        """全部项的 name，含停用的。"""
        self._watch.refresh()
        return _names_of(self._entries)

    def health(self) -> str | None:
        """ok、degraded；没有信任配置文件也没有环境变量项时为 None。"""
        if not self._path:
            return None
        state = self._watch.state()
        # 缺省路径上启动后才出现的坏文件：还没有读成功过也要报 degraded。
        return state if state != OK or self._content is not None or self._fixed else None

    def _reload(self) -> None:
        if not self._path:
            return
        if not os.path.isfile(self._path):
            if self._content is None:
                return
            raise TrustError(f"信任配置文件不存在了: {self._path}", "file_error")
        content, problem = read_trust_file(self._path)
        if content == self._content:
            return
        self._publish(check_rows(parse_rows(content, self._path), self._fixed), content)
        if problem:
            logging.getLogger("u8co.api").warning("%s: %s", self._path, problem)

    def _publish(self, found: tuple[TrustEntry, ...], content: bytes) -> None:
        old = self._entries

        def publish() -> None:
            self._entries, self._content = found, content

        try:
            publish_names(self._keys, lambda: _names_of(found), publish)
        except KeyFileError as exc:
            raise TrustError(str(exc), field="name") from None
        if self._retire is not None:
            self._retire(_changed_sources(old, found))


def load_rows(path: str, create: bool = False) -> list:
    """读出校验过的文件内容。create 为真且文件不存在时返回空数组。"""
    if create and not os.path.exists(path):
        return []
    rows = parse_rows(read_trust_file(path)[0], path)
    for row in rows:
        check_entry(row)
    return rows


def edit_rows(
    path: str, fixed: tuple[TrustEntry, ...], create: bool = False, warnings: list[str] | None = None
) -> AbstractContextManager[list]:
    """加锁读出各项，正常离开时整体校验（含环境变量项）并写回。"""
    kind = ManagedFile(
        label="信任配置文件",
        error=TrustError,
        load=load_rows,
        check=lambda rows: check_rows(rows, fixed),
        remedy="先删除不用的信任项",
        verify="oidc list",
    )
    return edit_file(kind, path, create, warnings)
