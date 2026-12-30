"""部署目录里归 u8co-api setup 管的部分。setup、备份和还原只认这一部分。

配置文件是 .env、compose.yml、compose.override.yml（可选）和 secrets/、keys/、config/、events/ 下的文件；data/ 是运行数据，backup/ 是还原前备份。
桥共享密钥和调用方密钥固定在标准位置；其他引用文件的设置、分流桥和事件服务引用的文件要在上述四个目录里。
"""

from __future__ import annotations

import json
import os
import posixpath
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass

from u8co_api import secure_files
from u8co_api.backup_file import FILE_SETTINGS, BackupError, safe_path
from u8co_api.setup_dir import COMPOSE, EVENTS_MOUNT, NATIVE, Layout, SetupError, read_bytes
from u8co_api.trust import DEFAULT_TRUST_FILE
from u8co_api.write_policy_manage import PREVIOUS

BRIDGE_SECRET_MOUNT = "/run/secrets/u8co_bridge_secret"
COMPOSE_OVERRIDE = "compose.override.yml"
ROOT_FILES = (".env", "compose.yml", COMPOSE_OVERRIDE)
CONFIG_DIRS = ("secrets", "keys", "config", "events")
FIXED = {"U8CO_BRIDGE_SECRET_FILE": "secrets/bridge.secret", "U8CO_KEYS_FILE": "keys/u8co-keys.json"}
EVENTS_CONFIG = "events/config.json"
POLICY = "U8CO_WRITE_POLICY_FILE"
TRUST = "U8CO_TRUST_FILE"
# 空的调用方密钥名单：设置指向的密钥文件不存在时服务启动不了。
EMPTY_KEYS = b'{\n  "version": 1,\n  "keys": []\n}\n'
# 新部署的写入策略：不加任何限制，与没有策略相同；有了文件，policy freeze 等命令立即可用。
OPEN_POLICY = b'{\n  "version": 1,\n  "unlisted": "allow"\n}\n'
EMPTY_TRUST = b"[]\n"
ROUTES = "U8CO_BRIDGE_ROUTES_FILE"
TLS_CERT = "config/server.crt"
TLS_KEY = "config/server.key"
TLS_CERT_SETTING = "U8CO_TLS_CERT_FILE"
TLS_KEY_SETTING = "U8CO_TLS_KEY_FILE"
TLS_KEY_PASSWORD_SETTING = "U8CO_TLS_KEY_PASSWORD_FILE"
_SKIP = (".lock", ".tmp")
# 文件的用途，决定属主和权限（access）。使用者的：docker compose 和使用者读写。
_USER = "user"
# 仅归使用者读写（如 compose.override.yml，可能含本机凭据）。
_USER_PRIVATE = "user_private"
# 服务只读、内容不怕看：沿用原来的属主，服务原来读得到的还原后仍读得到。
_SHARED = "shared"
# 服务读，policy 和 oidc 命令以服务账户修改。
_EDITED = "edited"
# 其余一律按私密文件，只给服务账户读。
_PRIVATE = "private"
_BY_SETTING = {
    TRUST: _EDITED,
    POLICY: _EDITED,
    "U8CO_TLS_CERT_FILE": _SHARED,
    "U8CO_IC_MAP_FILE": _SHARED,
    "U8CO_MGMT_LINES_FILE": _SHARED,
    "U8CO_MGMT_BS_LINES_FILE": _SHARED,
    ROUTES: _SHARED,
}
# 没有设置引用的文件按标准位置。
_BY_PLACE = {
    ".env": _USER,
    "compose.yml": _USER,
    COMPOSE_OVERRIDE: _USER_PRIVATE,
    EVENTS_CONFIG: _SHARED,
    "config/write-policy.json": _EDITED,
    "config/write-policy.json" + PREVIOUS: _EDITED,
    "config/u8co-trust.json": _EDITED,
    "config/server.crt": _SHARED,
    "config/ic-map.json": _SHARED,
    "config/mgmt-lines.json": _SHARED,
    "config/mgmt-bs-lines.json": _SHARED,
}

# 部署目录里的相对路径 → 内容；没有这个文件时为 None。
Read = Callable[[str], "bytes | None"]


@dataclass(frozen=True)
class Reference:
    # 给使用者看的出处。
    label: str
    value: str
    # 引用它的环境变量；分流桥和事件服务配置里的引用为空串。
    setting: str = ""
    rel: str = ""


@dataclass(frozen=True)
class Scan:
    files: list[str]
    links: list[str]
    # 不是配置文件（程序等），不备份也不删。
    others: list[str]


def relative(found: Layout, value: str) -> str | None:
    """服务看到的路径 → 部署目录里的相对路径；不在部署目录里为 None。"""
    if found.runtime != COMPOSE:
        path, root = os.path.normpath(value), found.root.rstrip(os.sep) + os.sep
        return path[len(root) :].replace(os.sep, "/") if path.startswith(root) else None
    if value == BRIDGE_SECRET_MOUNT:
        return FIXED["U8CO_BRIDGE_SECRET_FILE"]
    text = posixpath.normpath(value)
    if text.startswith(EVENTS_MOUNT + "/"):
        return "events" + text[len(EVENTS_MOUNT) :]
    return text[1:] if text.startswith(("/config/", "/keys/")) else None


def is_managed(rel: str) -> bool:
    return rel in ROOT_FILES or ("/" in rel and rel.split("/")[0] in CONFIG_DIRS)


def reader(found: Layout) -> Read:
    """读部署目录里现有的文件；不跟随链接。"""
    return lambda rel: read_bytes(found, found.path(*rel.split("/")))


def file_settings(found: Layout, env: Mapping[str, str]) -> dict[str, str]:
    """引用文件的设置：环境变量名 → 路径。容器部署里由 compose.yml 给出的也算上。"""
    values = {name: env[name] for name in FILE_SETTINGS if env.get(name)}
    if found.runtime == COMPOSE:
        values.setdefault("U8CO_BRIDGE_SECRET_FILE", BRIDGE_SECRET_MOUNT)
        values.setdefault("U8CO_KEYS_FILE", "/keys/u8co-keys.json")
        values.setdefault(TRUST, "/config/u8co-trust.json")
    return values


def _object(data: bytes | None) -> dict:
    try:
        value = json.loads((data or b"{}").decode("utf-8-sig"))
    except (UnicodeDecodeError, ValueError, RecursionError):
        return {}
    return value if isinstance(value, dict) else {}


def _json(found: Layout, rel: str | None, read: Read) -> dict:
    """引用了别的文件的配置；没有或写坏了时当作没有引用（服务启动时会报）。"""
    return {} if rel is None or not is_managed(rel) else _object(read(rel))


def _section(document: dict, key: str) -> dict:
    value = document.get(key)
    return value if isinstance(value, dict) else {}


def _stripped(value: object) -> str:
    # 事件服务读字符串设置时去掉首尾空白，这里的判断要与它一致。
    return value.strip() if isinstance(value, str) else ""


def push_settings(data: bytes | None) -> dict | None:
    """事件服务配置（events/config.json 的内容）用 HTTP 推送时返回它的 push 一节，否则 None。"""
    document = _object(data)
    if _stripped(_section(document, "publisher").get("kind")) != "http":
        return None
    push = _section(document, "push")
    return {**push, "url": _stripped(push.get("url"))}


def _rows(document: dict, key: str) -> list[dict]:
    rows = document.get(key)
    return [row if isinstance(row, dict) else {} for row in rows] if isinstance(rows, list) else []


def event_files(document: dict) -> list[tuple[str, dict, str]]:
    """事件服务配置里引用配置文件的字段：（名称, 所在对象, 键）。"""
    rows = enumerate(_rows(document, "accounts"))
    fields = [(f"accounts[{index}].operator_file", row, "operator_file") for index, row in rows]
    named = (("bridge", "secret_file"), ("push", "secret_file"), ("push", "ca_file"))
    return fields + [(f"{name}.{key}", _section(document, name), key) for name, key in named]


def event_paths(document: dict) -> list[tuple[dict, str]]:
    """事件服务配置里的全部路径字段（所在对象, 键）：引用的配置文件，加上 Redis 口令文件和状态库。"""
    others = [(_section(document, "redis"), "password_file"), (document, "state_path")]
    return [(holder, key) for _name, holder, key in event_files(document)] + others


def route_paths(document: dict) -> list[tuple[dict, str]]:
    """分流桥文件里的全部路径字段（所在对象, 键）。"""
    return [(row, "secret_file") for row in _rows(document, "routes")]


def routes(found: Layout, env: Mapping[str, str], read: Read) -> list[dict]:
    """分流桥文件里的路由；没设或读不出时为空。"""
    value = env.get(ROUTES, "")
    return _rows(_json(found, relative(found, value) if value else None, read), "routes")


def routed_urls(found: Layout, env: Mapping[str, str], read: Read) -> dict[str, str]:
    """走分流桥的账套 → 桥地址。"""
    return {
        acc: str(row.get("url") or "").rstrip("/")
        for row in routes(found, env, read)
        for acc in (row["accounts"] if isinstance(row.get("accounts"), list) else ())
        if isinstance(acc, str)
    }


def _nested(found: Layout, env: Mapping[str, str], read: Read) -> list[tuple[str, object]]:
    refs = [
        (f"{ROUTES} 的 routes[{i}].secret_file", row.get("secret_file"))
        for i, row in enumerate(routes(found, env, read))
    ]
    events = event_files(_json(found, EVENTS_CONFIG, read))
    return refs + [(f"{EVENTS_CONFIG} 的 {name}", holder.get(key)) for name, holder, key in events]


def references(found: Layout, env: Mapping[str, str], read: Read) -> list[Reference]:
    """配置引用的全部文件。"""
    named = [Reference(name, value, name) for name, value in file_settings(found, env).items()]
    # 直接部署没设信任配置时服务读缺省路径。
    if found.runtime == NATIVE and not env.get(TRUST) and os.path.isfile(DEFAULT_TRUST_FILE):
        named.append(Reference("U8CO_TRUST_FILE（缺省路径）", DEFAULT_TRUST_FILE, TRUST))
    named += [Reference(label, value) for label, value in _nested(found, env, read) if isinstance(value, str) and value]
    return [Reference(one.label, one.value, one.setting, relative(found, one.value) or "") for one in named]


def _inside(one: Reference) -> bool:
    fixed = FIXED.get(one.setting)
    return one.rel == fixed if fixed else is_managed(one.rel) and "/" in one.rel


def require_managed(found: Layout, env: Mapping[str, str], read: Read | None = None) -> list[Reference]:
    """配置引用的文件都在管理范围内时返回它们，否则拒绝并列出全部在外的。"""
    refs = references(found, env, read or reader(found))
    outside = [f"{one.label}={one.value}" for one in refs if not _inside(one)]
    if outside:
        raise SetupError(
            f"以下配置指向 setup 管理范围之外（两项密钥位于标准位置 {'、'.join(FIXED.values())}，其余文件位于 "
            f"{'、'.join(f'{name}/' for name in CONFIG_DIRS)}），未作任何更改: {'；'.join(outside)}。"
            "请使用 setup --check 排查现有部署，或将文件移至上述位置并修正配置后重试"
        )
    return refs


def _unreadable(exc: OSError) -> None:
    raise SetupError(f"无法读取目录: {exc.filename}（{exc.strerror}）")


def _walk(found: Layout) -> tuple[list[str], list[str]]:
    files, links = [], []
    for name in (*ROOT_FILES, *CONFIG_DIRS):
        path = found.path(name)
        if os.path.islink(path):
            links.append(path)
        elif os.path.isfile(path) and name in ROOT_FILES:
            files.append(path)
        elif os.path.isdir(path):
            for folder, dirs, names in os.walk(path, onerror=_unreadable):
                entries = [os.path.join(folder, item) for item in names]
                below = [*entries, *(os.path.join(folder, sub) for sub in dirs)]
                links += [item for item in below if os.path.islink(item)]
                files += [item for item in entries if not os.path.islink(item)]
    return files, links


def _is_config(rel: str) -> bool:
    try:
        safe_path(rel)
    except BackupError:
        return False
    return True


def scan(found: Layout) -> Scan:
    """管理范围里现有的文件（锁文件和临时文件除外）。"""
    files, links = (
        [os.path.relpath(path, found.root).replace(os.sep, "/") for path in group] for group in _walk(found)
    )
    files = sorted(rel for rel in files if not rel.endswith(_SKIP) and secure_files.STAGE_PREFIX not in rel)
    return Scan(
        [rel for rel in files if _is_config(rel)],
        sorted(links),
        [rel for rel in files if not _is_config(rel)],
    )


def settings_of(refs: Sequence[Reference]) -> dict[str, str]:
    """相对路径 → 引用它的设置。几个设置指向同一个文件时取私密的那个（证书和私钥可以在一个文件里）。"""
    found: dict[str, str] = {}
    for one in refs:
        if one.rel not in found or found[one.rel] in _BY_SETTING:
            found[one.rel] = one.setting
    return found


def access(found: Layout, rel: str, settings: Mapping[str, str]) -> secure_files.Access:
    """按用途定属主和权限：先看引用它的设置（settings_of），没有的按位置。setup 和还原都用它。"""
    if rel.startswith("keys/"):
        return secure_files.Access(0o600, found.service)
    setting = settings.get(rel, "")
    # 写入策略的上一版与它本身一样；有设置直接引用的文件以那项设置为准。
    if rel not in settings and settings.get(rel.removesuffix(PREVIOUS)) == POLICY:
        setting = POLICY
    # 路由、事件配置里引用的密钥没有对应的设置（空串），同样按私密。
    named = bool(setting) or rel in settings
    role = _BY_SETTING.get(setting, _PRIVATE) if named else _BY_PLACE.get(rel, _PRIVATE)
    if role == _PRIVATE:
        return secure_files.Access(0o400, found.service)
    if role == _USER_PRIVATE:
        return secure_files.Access(0o600, found.user)
    return secure_files.Access(0o644, {_USER: found.user, _EDITED: found.service}.get(role))


def directories(found: Layout, new: bool = False) -> list[tuple[str, int, tuple[int, int] | None]]:
    """标准目录的（路径, 权限, 属主）。config/ 只在新部署或还没有时给出：已有的保持原样。"""
    items = [
        (found.root, 0o755, found.user),
        # secrets/ 要让执行 docker compose 的账户能进入；里面的文件只给服务账户读。
        (found.path("secrets"), 0o755, found.user),
        (found.path("keys"), 0o700, found.service),
        (found.path("data"), 0o700, found.service),
    ]
    config = found.path("config")
    if new or not os.path.isdir(config):
        # policy 和 oidc 命令以服务账户在这里替换文件。
        items.append((config, 0o755, found.service))
    return items
