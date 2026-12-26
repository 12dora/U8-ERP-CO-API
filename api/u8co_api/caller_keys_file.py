"""调用方密钥文件（U8CO_KEYS_FILE）的格式：解析、校验和密钥的写法。运行时用 caller_keys，命令用 keys_cli。

文件是 {"version": 1, "keys": [...]}，只存密钥正文的 SHA-256。任何一项不合规则整份文件无效，抛 KeyFileError；
错误消息不回显编号、摘要和名称的原值，避免把误填的密钥带进日志。
"""

from __future__ import annotations

import base64
import hashlib
import json
import os
import re
import secrets
import stat
import threading
from collections.abc import Callable
from dataclasses import dataclass, field
from datetime import datetime, timezone
from ipaddress import IPv4Network, IPv6Address, IPv6Network, ip_address, ip_network

from u8co_api.caller_rules import OperatorRule, RuleError, is_name, parse_accounts, parse_flag, parse_operators
from u8co_api.file_store import FILE_LIMIT, StoreError
from u8co_api.private_file import NO_FOREIGN_WRITE, exposed, foreign_owner

VERSION = 1
PREFIX = "u8co_"
ALL_ACCOUNTS = "all"
LEVELS = ("read", "write", "mgmt")
OPTIONS = ("perm_evaluate", "stats", "account_ops", "on_behalf_header")

ACTIVE = "active"
DISABLED = "disabled"
EXPIRED = "expired"

_ID = re.compile(r"[0-9a-f]{16}\Z")
_TOKEN = re.compile(r"u8co_([0-9a-f]{16})_([A-Za-z0-9_-]{43})\Z")
_DIGEST = re.compile(r"[0-9a-f]{64}\Z")
_REQUIRED = ("id", "name", "secret_sha256", "accounts", "created_at")
_FIELDS = frozenset((*_REQUIRED, *LEVELS, *OPTIONS, "operators", "allowed_ips", "expires_at", "disabled"))

Network = IPv4Network | IPv6Network

# 可重入：对照时读对方的名称会触发对方重读，对方的换用也经过这把锁。
_PUBLISH = threading.RLock()


class KeyFileError(StoreError):
    """密钥文件或密钥参数有问题。"""


@dataclass(frozen=True)
class KeyEntry:
    """一把密钥。accounts 为 None 表示 U8CO_ACCOUNTS 里的全部账套；networks 为 None 表示不限来源地址。"""

    id: str
    name: str
    digest: bytes = field(repr=False)
    read: bool = False
    write: bool = False
    mgmt: bool = False
    perm_evaluate: bool = False
    stats: bool = False
    account_ops: bool = False
    on_behalf_header: bool = False
    accounts: tuple[str, ...] | None = None
    operators: OperatorRule | None = None
    networks: tuple[Network, ...] | None = None
    expires_at: datetime | None = None
    disabled: bool = False

    def state(self, now: datetime) -> str:
        if self.disabled:
            return DISABLED
        if self.expires_at is not None and now >= self.expires_at:
            return EXPIRED
        return ACTIVE

    def allows_peer(self, peer: str | None) -> bool:
        """peer 是 TCP 对端地址。IPv4 映射的 IPv6 地址按 IPv4 比较；取不到地址时只有不限来源的密钥可用。"""
        if self.networks is None:
            return True
        try:
            address = ip_address(peer or "")
        except ValueError:
            return False
        if isinstance(address, IPv6Address) and address.ipv4_mapped is not None:
            address = address.ipv4_mapped
        return any(address in network for network in self.networks)


def is_key_token(token: str) -> bool:
    """令牌是否按调用方密钥校验。只看前缀：带前缀而写法不对的一律拒绝，不转 OIDC。"""
    return token.startswith(PREFIX)


def split_token(token: str) -> tuple[str, str] | None:
    """密钥拆成（编号，正文）；写法不对返回 None。"""
    match = _TOKEN.fullmatch(token)
    return None if match is None else (match[1], match[2])


def secret_digest(secret: str) -> bytes:
    return hashlib.sha256(secret.encode("ascii")).digest()


def new_secret() -> str:
    return base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode("ascii")


def new_id(used: set[str]) -> str:
    while True:
        found = secrets.token_hex(8)
        if found not in used:
            return found


def token_of(key_id: str, secret: str) -> str:
    return f"{PREFIX}{key_id}_{secret}"


# ---- 时间 ----


def parse_time(raw: object, what: str) -> datetime:
    """带时区的 ISO 8601 时间，换成 UTC（舍去不足一秒的部分）。"""
    try:
        if not isinstance(raw, str):
            raise ValueError
        found = datetime.fromisoformat(raw)
        if found.tzinfo is None:
            raise ValueError
        return found.astimezone(timezone.utc).replace(microsecond=0)
    except (ValueError, OverflowError):
        raise KeyFileError(f"{what} 必须是带时区的 ISO 8601 时间，如 2027-01-01T00:00:00+08:00") from None


def format_time(value: datetime) -> str:
    return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


# ---- 读文件 ----


def read_key_file(path: str, check_owner: bool = True) -> bytes:
    """读文件内容并检查大小和权限：内容只有散列，别的账户可读无妨，可写不行（private_file）。

    服务读取时还要求属主是 root 或运行用户；管理命令可以由 root 处理服务用户的文件，不查属主。"""
    try:
        with open(path, "rb") as handle:
            content = handle.read(FILE_LIMIT + 1)
            problem = _writer_problem(handle.fileno(), check_owner)
    except OSError as exc:
        raise KeyFileError(f"无法读取密钥文件: {exc.strerror or type(exc).__name__}", "file_error") from None
    if len(content) > FILE_LIMIT:
        raise KeyFileError("密钥文件超过 1 MiB", "file_error")
    if problem:
        raise KeyFileError(problem, "file_error")
    return content


def _writer_problem(fd: int, check_owner: bool) -> str:
    if not stat.S_ISREG(os.fstat(fd).st_mode):
        return ""
    if exposed(fd, NO_FOREIGN_WRITE):
        return "密钥文件对属组或其他用户可写，应为 0600（Windows 上收紧 ACL）"
    if check_owner and foreign_owner(fd):
        return "密钥文件的属主应是运行服务的用户或 root"
    return ""


def parse_document(content: bytes) -> dict:
    """文件内容 → 校验过的 JSON 对象。"""
    try:
        document = json.loads(content.decode("utf-8-sig"), object_pairs_hook=_unique)
    except UnicodeDecodeError:
        raise KeyFileError("密钥文件不是 UTF-8 编码") from None
    except json.JSONDecodeError as exc:
        raise KeyFileError(f"密钥文件不是合法的 JSON（第 {exc.lineno} 行）") from None
    except (ValueError, RecursionError):
        raise KeyFileError("密钥文件不是合法的 JSON") from None
    parse_entries(document)
    return document


def _unique(pairs: list[tuple[str, object]]) -> dict:
    found = dict(pairs)
    if len(found) != len(pairs):
        raise KeyFileError("密钥文件里有重复的字段")
    return found


def parse_entries(document: object) -> tuple[KeyEntry, ...]:
    if not isinstance(document, dict) or set(document) != {"version", "keys"}:
        raise KeyFileError("密钥文件顶层必须是只含 version、keys 的对象")
    version = document["version"]
    if isinstance(version, bool) or version != VERSION:
        raise KeyFileError(f"密钥文件的 version 必须是 {VERSION}")
    if not isinstance(document["keys"], list):
        raise KeyFileError("密钥文件的 keys 必须是数组")
    entries = tuple(parse_key(item, f"密钥文件 keys[{index}]") for index, item in enumerate(document["keys"]))
    if len({entry.id for entry in entries}) != len(entries):
        raise KeyFileError("密钥文件里有重复的密钥编号")
    return entries


def refuse_shared_names(entries: tuple[KeyEntry, ...], trust_names: frozenset[str]) -> None:
    """密钥与 OIDC 信任项不能同名：name 是只读例外 callers、幂等记录和限流认的身份。"""
    shared = sorted({entry.name for entry in entries} & trust_names)
    if shared:
        raise KeyFileError(f"密钥的 name 与信任配置的 name 重复: {shared[0]}")


def publish_names(
    keys: Callable[[], tuple[KeyEntry, ...]],
    trust_names: Callable[[], frozenset[str]],
    publish: Callable[[], None],
) -> None:
    """密钥或信任项换用新内容的唯一入口：同一把锁内对照双方名称再换用，重名时抛 KeyFileError、不换用。
    否则两边同时各加一个同名项时，双方都对照到对方的旧内容。"""
    with _PUBLISH:
        refuse_shared_names(keys(), trust_names())
        publish()


def parse_key(item: object, where: str) -> KeyEntry:
    try:
        return _entry(item, where)
    except RuleError as exc:
        raise KeyFileError(str(exc)) from None


def _entry(item: object, where: str) -> KeyEntry:
    item = _checked_fields(item, where)
    flags = {key: parse_flag(item, key, where) for key in (*LEVELS, *OPTIONS, "disabled")}
    if not any(flags[key] for key in LEVELS):
        raise KeyFileError(f"{where} 至少要有 read、write、mgmt 中的一项为 true")
    parse_time(item["created_at"], f"{where} 的 created_at")
    expires = item.get("expires_at")
    return KeyEntry(
        id=item["id"],
        name=item["name"],
        digest=bytes.fromhex(item["secret_sha256"]),
        accounts=_accounts(item["accounts"], where),
        operators=parse_operators(item.get("operators"), where),
        networks=_networks(item.get("allowed_ips"), where),
        expires_at=None if expires is None else parse_time(expires, f"{where} 的 expires_at"),
        **flags,
    )


def _checked_fields(item: object, where: str) -> dict:
    if not isinstance(item, dict):
        raise KeyFileError(f"{where} 必须是对象")
    unknown = sorted(set(item) - _FIELDS)
    if unknown:
        raise KeyFileError(f"{where} 有未知字段: {', '.join(unknown)}")
    absent = [key for key in _REQUIRED if item.get(key) is None]
    if absent:
        raise KeyFileError(f"{where} 缺少: {', '.join(absent)}")
    if not isinstance(item["id"], str) or _ID.fullmatch(item["id"]) is None:
        raise KeyFileError(f"{where} 的 id 必须是 16 位小写十六进制")
    if not isinstance(item["name"], str) or not is_name(item["name"]):
        raise KeyFileError(f"{where} 的 name 必须以字母开头，只含字母、数字、下划线、连字符，最多 63 个字符")
    if not isinstance(item["secret_sha256"], str) or _DIGEST.fullmatch(item["secret_sha256"]) is None:
        raise KeyFileError(f"{where} 的 secret_sha256 必须是 64 位小写十六进制")
    return item


def _accounts(raw: object, where: str) -> tuple[str, ...] | None:
    return None if raw == ALL_ACCOUNTS else parse_accounts(raw, where)


def _networks(raw: object, where: str) -> tuple[Network, ...] | None:
    if raw is None:
        return None
    if not isinstance(raw, list) or not raw:
        raise KeyFileError(f"{where} 的 allowed_ips 必须是非空数组，不限来源时不写")
    return tuple(_network(item, where) for item in raw)


def _network(raw: object, where: str) -> Network:
    # 只收文本：ip_network 把整数也当地址。网段的主机位必须为 0，IPv4 不能写成 IPv6 映射地址。
    try:
        if not isinstance(raw, str):
            raise ValueError
        found = ip_network(raw)
    except ValueError:
        raise KeyFileError(f"{where} 的 allowed_ips 必须是 IP 地址或 CIDR 网段（主机位为 0）: {raw!r}") from None
    if isinstance(found, IPv6Network) and found.network_address.ipv4_mapped is not None:
        raise KeyFileError(f"{where} 的 allowed_ips 里 IPv4 地址直接写 IPv4: {raw!r}")
    return found
