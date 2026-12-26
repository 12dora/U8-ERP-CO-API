"""配置备份文件（*.u8co-backup）：一份口令保护的容器（sealed_file），里面是配置文件和它们的相对路径。

明文：{"format":"u8co-backup","version":1,"created_at","computer","platform":"windows|linux",
"parts":[{"name":"bridge|api|events","version","root","settings","clients","files":[{"path","setting","content"}]}]}。
Windows 侧是 api/windows/BackupCommon.ps1，引用文件的设置和机器相关的值两边一致（connection_vectors.json 的 backup_layout）。
备份只能在同一种系统上还原（Windows 到 Windows，Linux 到 Linux）。
"""

from __future__ import annotations

import json
import os
import re
from dataclasses import asdict, dataclass, field

from u8co_api import sealed_file

FORMAT = "u8co-backup"
VERSION = 1
SUFFIX = ".u8co-backup"
MIN_PASSWORD = 10
# 全部文件内容的上限；Windows PowerShell 5.1 读 JSON 最多约 2 MiB，外层要装得下。
MAX_CONTENT = 1024 * 1024
MAX_BYTES = 4 * 1024 * 1024
WINDOWS, LINUX = "windows", "linux"
BRIDGE, API, EVENTS = "bridge", "api", "events"

# 引用配置文件的设置，备份时连同文件一起带走。
FILE_SETTINGS = (
    "U8CO_KEYS_FILE",
    "U8CO_BRIDGE_SECRET_FILE",
    "U8CO_TRUST_FILE",
    "U8CO_WRITE_POLICY_FILE",
    "U8CO_TLS_CERT_FILE",
    "U8CO_TLS_KEY_FILE",
    "U8CO_TLS_KEY_PASSWORD_FILE",
    "U8CO_ACCOUNT_OPS_SECRET_FILE",
    "U8CO_IC_MAP_FILE",
    "U8CO_MGMT_LINES_FILE",
    "U8CO_MGMT_BS_LINES_FILE",
    "U8CO_BRIDGE_ROUTES_FILE",
)
# 随机器而变的值：还原时列出差异，可以保留本机的。
MACHINE = {
    BRIDGE: ("u8Server", "u8Home", "listenPrefix"),
    API: ("U8CO_BRIDGE_URL", "U8CO_PUBLISH", "U8CO_API_HOST", "U8CO_API_PORT"),
    # Windows 的事件推送服务；Linux 的事件服务配置在接口服务的部分里。
    EVENTS: ("bridge.base_url", "health.listen"),
}
_NOT_DIRS = frozenset(("bin", "app", "app.new", "app.old", "logs", "data", "backup", "results"))
_NOT_SUFFIXES = (".exe", ".dll", ".ps1", ".psm1", ".bat", ".cmd", ".vbs", ".js", ".config", ".com", ".msi", ".py")
_BAD_CHARS = re.compile(r"[\x00-\x1f\\:*?\"<>|]")
_NUMBERS = re.compile(r"\d+(\.\d+){0,3}")


class BackupError(ValueError):
    """备份文件读不了或内容不对。说明里不含文件内容。"""


_KIND = sealed_file.Kind(FORMAT, "备份文件", BackupError)


@dataclass(frozen=True)
class Entry:
    path: str
    content: bytes = field(repr=False)
    setting: str = ""


@dataclass(frozen=True)
class Part:
    name: str
    version: str
    root: str
    files: tuple[Entry, ...]
    settings: dict[str, str] = field(default_factory=dict)
    clients: tuple[str, ...] = ()


@dataclass(frozen=True)
class Backup:
    created_at: str
    computer: str
    platform: str
    parts: tuple[Part, ...]

    def part(self, name: str) -> Part | None:
        return next((item for item in self.parts if item.name == name), None)


def check_password(password: str) -> str:
    if len(password) < MIN_PASSWORD:
        raise BackupError(f"备份口令至少 {MIN_PASSWORD} 个字符")
    return password


def safe_path(path: str) -> str:
    """备份里的相对路径：只能落在运行目录里，不能是程序文件、日志和数据目录。"""
    parts = path.split("/") if isinstance(path, str) else [""]
    bad = any(item in ("", ".", "..") or item[-1] in ". " or _BAD_CHARS.search(item) for item in parts)
    if bad or (len(parts) > 1 and parts[0].lower() in _NOT_DIRS) or parts[-1].lower().endswith(_NOT_SUFFIXES):
        raise BackupError(f"备份里的文件路径不允许: {path!r}")
    return path


def is_newer(backup: str, installed: str) -> bool:
    """backup 的版本号是否高于 installed；任一方认不出版本号时按不高于处理。"""
    found = [_NUMBERS.match(text or "") for text in (backup, installed)]
    if not all(found):
        return False
    first, second = ([int(item) for item in match.group(0).split(".")] + [0, 0, 0] for match in found)
    return first[:4] > second[:4]


def pack(backup: Backup, password: str) -> bytes:
    """加密后的文件内容。"""
    check_password(password)
    if sum(len(entry.content) for part in backup.parts for entry in part.files) > MAX_CONTENT:
        raise BackupError("配置文件合计超过 1 MiB，不能备份")
    parts = [
        {**asdict(part), "files": [{**asdict(one), "content": sealed_file.b64(one.content)} for one in part.files]}
        for part in backup.parts
    ]
    document = {"format": FORMAT, "version": VERSION, **asdict(backup), "parts": parts}
    plain = json.dumps(document, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    sealed = sealed_file.seal(_KIND, plain, password, (os.urandom(16), os.urandom(16)))
    return (json.dumps(sealed, separators=(",", ":")) + "\n").encode("ascii")


def unpack(data: bytes, password: str) -> Backup:
    if len(data) > MAX_BYTES:
        raise BackupError("备份文件超过 4 MiB")
    outer = _json(data)
    if "encryption" not in outer:
        raise BackupError("备份文件没有口令保护，不是本程序写的备份")
    return _backup(_json(sealed_file.open_sealed(_KIND, outer, password)))


def _json(data: bytes) -> dict:
    try:
        value = json.loads(data.decode("utf-8-sig"))
    except (UnicodeDecodeError, ValueError, RecursionError):
        raise BackupError("不是备份文件（应为 UTF-8 JSON）") from None
    if not isinstance(value, dict) or value.get("format") != FORMAT:
        raise BackupError("不是备份文件（format 应为 u8co-backup）")
    if value.get("version") != VERSION:
        raise BackupError(f"无法识别的备份文件版本 {value.get('version')!r}，请升级本程序")
    return value


def _backup(document: dict) -> Backup:
    try:
        parts = tuple(_part(item) for item in document["parts"])
        platform = document["platform"]
        found = Backup(str(document["created_at"]), str(document["computer"]), platform, parts)
    except (KeyError, TypeError, AttributeError):
        raise BackupError("备份文件内容不完整") from None
    names = [part.name for part in parts]
    if platform not in (WINDOWS, LINUX) or len(set(names)) != len(names) or set(names) - {BRIDGE, API, EVENTS}:
        raise BackupError("备份文件内容无效")
    return found


def _part(item: dict) -> Part:
    files = tuple(
        Entry(safe_path(one["path"]), sealed_file.from_b64(_KIND, one["content"]) if one["content"] else b"",
              str(one.get("setting") or ""))
        for one in item["files"]
    )  # fmt: skip
    settings = {str(name): str(value) for name, value in (item.get("settings") or {}).items()}
    clients = tuple(str(one) for one in item.get("clients") or ())
    return Part(item["name"], str(item.get("version") or ""), str(item.get("root") or ""), files, settings, clients)
