"""桥的连接文件（*.u8co-connect）：一份 JSON，带桥地址、共享密钥和账套名单。

文件里有共享密钥：按私密文件创建，经安全渠道传给目标计算机，导入后删除。可用口令保护（容器见 sealed_file）。
Windows 侧的写方是 api/windows/ConnectionFile.ps1，两边共用 api/tests/connection_vectors.json 核对。
"""

from __future__ import annotations

import json
import os
import re
from dataclasses import dataclass, field
from datetime import datetime, timezone

from u8co_api import sealed_file, secure_files
from u8co_api.config import bridge_url_error
from u8co_api.sealed_file import ITERATIONS

FORMAT = "u8co-connect"
VERSION = 1
SUFFIX = ".u8co-connect"
MAX_BYTES = 65536
_SECRET = re.compile(r"^[0-9a-f]{64}\Z")
_ACCOUNT = re.compile(r"^[0-9]{3}\Z")


class ConnectFileError(ValueError):
    """连接文件读不了或内容不对。说明里不含文件内容。"""


class PasswordRequired(ConnectFileError):
    """文件受口令保护而没给口令。"""


_KIND = sealed_file.Kind(FORMAT, "连接文件", ConnectFileError)


@dataclass(frozen=True)
class Connection:
    bridge_url: str
    secret: str = field(repr=False)
    accounts: tuple[str, ...] = ()
    read_only_accounts: tuple[str, ...] = ()
    bridge_version: str = ""
    created_at: str = ""


def dumps(connection: Connection, password: str = "") -> bytes:
    """连接文件的内容。给了口令时加密。"""
    plain = _plain_text(connection)
    if not password:
        return plain
    return _document(seal(plain, password, os.urandom(16), os.urandom(16)))


def write(path: str, connection: Connection, password: str = "") -> None:
    """写连接文件，只有当前账户（Windows 上另加 SYSTEM、Administrators）能读。"""
    secure_files.write(path, dumps(connection, password))


def loads(data: bytes, password: str = "") -> Connection:
    """解析连接文件。受保护而口令为空时抛 PasswordRequired；给了口令而文件没有口令保护时拒绝。"""
    document = _parse(data)
    if "encryption" in document:
        if not password:
            raise PasswordRequired("连接文件受口令保护，需要口令")
        document = _parse(open_sealed(document, password))
    elif password:
        # 没有保护的文件谁都能改：可能在传递中被换成了别人的桥地址和密钥。
        raise ConnectFileError("给了口令，但连接文件没有口令保护：可能被换过，不予使用")
    return _connection(document)


def read(path: str, password: str = "") -> Connection:
    try:
        with open(path, "rb") as handle:
            data = handle.read(MAX_BYTES + 1)
    except OSError as exc:
        raise ConnectFileError(f"无法读取连接文件: {path}（{exc.strerror}）") from None
    return loads(data, password)


def seal(plain: bytes, password: str, salt: bytes, iv: bytes, iterations: int = ITERATIONS) -> dict:
    """加密后的外层文档。salt、iv 各 16 字节，每个文件随机取。"""
    return sealed_file.seal(_KIND, plain, password, (salt, iv), iterations)


def open_sealed(document: dict, password: str) -> bytes:
    """核对校验值后解密，返回明文文档的字节。"""
    return sealed_file.open_sealed(_KIND, document, password)


def _plain_text(connection: Connection) -> bytes:
    created = connection.created_at or datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return _document(
        {
            "format": FORMAT,
            "version": VERSION,
            "bridge_url": connection.bridge_url,
            "secret": connection.secret,
            "accounts": list(connection.accounts),
            "read_only_accounts": list(connection.read_only_accounts),
            "bridge_version": connection.bridge_version,
            "created_at": created,
        }
    )


def _document(value: dict) -> bytes:
    return (json.dumps(value, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")


def _parse(data: bytes) -> dict:
    if len(data) > MAX_BYTES:
        raise ConnectFileError("连接文件超过 64 KiB")
    try:
        value = json.loads(data.decode("utf-8-sig"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        raise ConnectFileError("不是连接文件（应为 UTF-8 JSON）") from None
    if not isinstance(value, dict) or value.get("format") != FORMAT:
        raise ConnectFileError("不是连接文件（format 应为 u8co-connect）")
    if value.get("version") != VERSION:
        raise ConnectFileError(f"无法识别的连接文件版本 {value.get('version')!r}，请升级本程序")
    return value


def _connection(value: dict) -> Connection:
    url, secret = value.get("bridge_url"), value.get("secret")
    if not isinstance(url, str) or bridge_url_error(url.rstrip("/")):
        raise ConnectFileError("bridge_url 必须是 http(s)://主机[:端口]/u8co")
    if not isinstance(secret, str) or _SECRET.fullmatch(secret) is None:
        raise ConnectFileError("secret 必须是 64 位小写十六进制")
    accounts = _accounts(value.get("accounts"), "accounts")
    read_only = _accounts(value.get("read_only_accounts", []), "read_only_accounts")
    if not set(read_only) <= set(accounts):
        raise ConnectFileError("read_only_accounts 里的账套必须都在 accounts 里")
    texts = {key: str(value.get(key) or "") for key in ("bridge_version", "created_at")}
    return Connection(url.rstrip("/"), secret, accounts, read_only, **texts)


def _accounts(value: object, name: str) -> tuple[str, ...]:
    if not isinstance(value, list) or not all(isinstance(item, str) and _ACCOUNT.fullmatch(item) for item in value):
        raise ConnectFileError(f"{name} 必须是三位账套号的列表")
    return tuple(dict.fromkeys(value))
