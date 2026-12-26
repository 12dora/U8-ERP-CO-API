"""调用方密钥的校验（Authorization: Bearer u8co_<编号>_<正文>）。结果与 OIDC 令牌一样是 auth.Caller，权限判断不分两套。

密钥文件的内容最多每秒核对一次，变了就换；新内容无效时继续用上一份有效内容并报 degraded。
校验失败对外只有一种 401；原因（KeyRefused.reason）只写进审计。
"""

from __future__ import annotations

import hmac
import secrets
import time
from collections.abc import Callable
from datetime import datetime, timezone

from u8co_api.auth import Caller
from u8co_api.caller_keys_file import (
    ACTIVE,
    KeyEntry,
    KeyFileError,
    parse_document,
    parse_entries,
    publish_names,
    read_key_file,
    secret_digest,
    split_token,
)
from u8co_api.file_store import Watch

# 编号不存在时也做同样的摘要比较，响应时间不透露编号是否存在。
_NO_KEY = secrets.token_bytes(32)


class KeyRefused(Exception):
    """密钥不被接受。reason、key_id 只用于审计；不带密钥正文。"""

    def __init__(self, reason: str, key_id: str | None = None) -> None:
        super().__init__(reason)
        self.reason = reason
        self.key_id = key_id


class KeyStore:
    """一份密钥文件。构造时文件有问题抛 KeyFileError。trust_names() 给出当前全部信任项的 name。"""

    def __init__(
        self, path: str, trust_names: Callable[[], frozenset[str]] = frozenset, *, clock=time.monotonic
    ) -> None:
        self._path = path
        self._trust_names = trust_names
        self._content: bytes | None = None
        self._keys: dict[str, KeyEntry] = {}
        self._reload()
        self._watch = Watch("U8CO_KEYS_FILE", self._reload, clock)

    def verify(self, token: str, peer: str | None) -> Caller:
        """核对密钥和来源地址（TCP 对端）。不通过抛 KeyRefused。"""
        self._watch.refresh()
        parts = split_token(token)
        if parts is None:
            raise KeyRefused("malformed")
        key_id, secret = parts
        entry = self._keys.get(key_id)
        same = hmac.compare_digest(secret_digest(secret), _NO_KEY if entry is None else entry.digest)
        if entry is None:
            raise KeyRefused("unknown_key", key_id)
        if not same:
            raise KeyRefused("wrong_secret", key_id)
        state = entry.state(datetime.now(timezone.utc))
        if state != ACTIVE:
            raise KeyRefused(state, key_id)
        if not entry.allows_peer(peer):
            raise KeyRefused("address", key_id)
        return _caller(entry)

    def entries(self) -> tuple[KeyEntry, ...]:
        """全部密钥，含停用和到期的。"""
        self._watch.refresh()
        return tuple(self._keys.values())

    def active(self) -> tuple[KeyEntry, ...]:
        """当前可用的密钥（未停用、未到期）。"""
        now = datetime.now(timezone.utc)
        return tuple(entry for entry in self.entries() if entry.state(now) == ACTIVE)

    def health(self) -> str:
        return self._watch.state()

    def _reload(self) -> None:
        content = read_key_file(self._path)
        if content == self._content:
            return
        entries = parse_entries(parse_document(content))

        def publish() -> None:
            self._keys = {entry.id: entry for entry in entries}
            self._content = content

        publish_names(lambda: entries, self._trust_names, publish)


def _caller(entry: KeyEntry) -> Caller:
    return Caller(
        client_id=entry.id,
        name=entry.name,
        write=entry.write,
        read=entry.read,
        accounts=None if entry.accounts is None else frozenset(entry.accounts),
        mgmt=entry.mgmt,
        perm_evaluate=entry.perm_evaluate,
        on_behalf_header=entry.on_behalf_header,
        operators=entry.operators,
        stats=entry.stats,
        account_ops=entry.account_ops,
        identity=entry.name,
    )


def open_store(path: str, trust_names: Callable[[], frozenset[str]]) -> KeyStore | None:
    """按配置打开；没设 U8CO_KEYS_FILE 时为 None。文件有问题时进程起不来。"""
    if not path:
        return None
    try:
        return KeyStore(path, trust_names)
    except KeyFileError as exc:
        raise SystemExit(f"U8CO_KEYS_FILE: {exc}") from None
