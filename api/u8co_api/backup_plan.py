"""从备份算出 Linux 部署目录里要写和要删的内容：还原后就是备份时的配置。什么都不写。"""

from __future__ import annotations

import json
from dataclasses import dataclass, field

from u8co_api import managed_dir
from u8co_api.backup_file import (
    API,
    BRIDGE,
    FILE_SETTINGS,
    LINUX,
    MACHINE,
    Backup,
    BackupError,
    Part,
    is_newer,
)
from u8co_api.caller_keys_file import KeyFileError, parse_document
from u8co_api.setup_dir import COMPOSE, NATIVE, Layout, SetupError, merge_env, parse_env, read_env
from u8co_api.setup_plan import program_version

# 部署在哪个版本的镜像是这台机器的事，已有部署时总是保留。
_INSTALLED = ("U8CO_VERSION", "U8CO_IMAGE_PREFIX")
_KINDS = {COMPOSE: "容器部署", NATIVE: "直接部署"}
# .env 里值是路径的设置：引用的配置文件，加上 setup 写的统计库和审计目录。
_ENV_PATHS = (*FILE_SETTINGS, "U8CO_STATS_DB", "U8CO_AUDIT_DIR")


@dataclass
class Plan:
    files: dict[str, bytes] = field(default_factory=dict)
    # 相对路径 → 引用它的设置，写入时按用途定权限。
    settings: dict[str, str] = field(default_factory=dict)
    # 现有而备份里没有的文件。
    removed: list[str] = field(default_factory=list)
    notes: list[str] = field(default_factory=list)
    differences: list[tuple[str, str, str]] = field(default_factory=list)


def make(backup: Backup, found: Layout, keep_machine: bool) -> Plan:
    part = _usable(backup, found)
    present = read_env(found)
    if present:
        managed_dir.require_managed(found, present)
    scan = managed_dir.scan(found)
    if scan.links:
        raise SetupError("部署目录中存在符号链接，请删除或替换为实际文件后再还原: " + "、".join(scan.links))
    if scan.files and not present:
        raise SetupError(
            f"目录中存在配置文件，但 {found.env} 缺失或为空：无法备份现有配置，未作任何更改。请找回 .env 后重试，"
            "或将这些文件移至其他目录后再还原至空目录: " + "、".join(scan.files)
        )
    plan = Plan()
    plan.differences = [
        (name, part.settings.get(name, ""), present[name])
        for name in MACHINE[API]
        if name in present and part.settings.get(name, "") != present[name]
    ]
    _fill(plan, part, found)
    _keep_local(plan, present, keep_machine)
    if present:
        plan.notes += _moved_accounts(plan, found, present)
    _check(plan, found)
    plan.removed = [rel for rel in scan.files if rel not in plan.files and rel != managed_dir.COMPOSE_OVERRIDE]
    if managed_dir.COMPOSE_OVERRIDE in scan.files and managed_dir.COMPOSE_OVERRIDE not in plan.files:
        plan.notes.append("备份中不含 compose.override.yml，保留当前文件")
    return plan


def _usable(backup: Backup, found: Layout) -> Part:
    if backup.platform != LINUX:
        raise BackupError("备份来自 Windows，仅可在 Windows 上使用 restore-config.ps1 还原")
    part = backup.part(API)
    if part is None or backup.part(BRIDGE):
        raise BackupError("备份里应当只有接口服务的部分")
    if is_newer(part.version, program_version()):
        raise BackupError(f"备份来自更高版本 {part.version}，本程序是 {program_version()}，先升级")
    runtime = COMPOSE if any(entry.path == "compose.yml" for entry in part.files) else NATIVE
    if runtime != found.runtime:
        raise BackupError(f"备份是{_KINDS[runtime]}的，本目录按{_KINDS[found.runtime]}处理；两种部署方式之间不能还原")
    return part


def _moved(path: str, data: bytes, old_root: str, new_root: str) -> bytes:
    """直接部署换了目录：.env、事件配置和分流桥文件里的路径字段改指新目录，地址等其他值原样保留。"""
    old, new = old_root.rstrip("/") + "/", new_root.rstrip("/") + "/"
    if old == new:
        return data
    if path == ".env":
        return _moved_env(data, old, new)
    fields = managed_dir.event_paths if path == managed_dir.EVENTS_CONFIG else managed_dir.route_paths
    try:
        document = json.loads(data.decode("utf-8-sig"))
        holders = fields(document)
    except (ValueError, AttributeError):
        # 写坏了的配置里没有可认的字段；服务启动时会报。
        return data
    return _document(document) if _remap(holders, old, new) else data


def _moved_env(data: bytes, old: str, new: str) -> bytes:
    # 按新值重新加引号。
    text = data.decode("utf-8-sig")
    paths = {name: value for name, value in parse_env(text).items() if name in _ENV_PATHS}
    return merge_env(text, paths).encode("utf-8") if _remap([(paths, name) for name in paths], old, new) else data


def _remap(holders: list[tuple[dict, str]], old: str, new: str) -> bool:
    """以旧目录开头的路径改到新目录下；有改动时返回 True。"""
    moved = False
    for holder, key in holders:
        value = holder.get(key)
        if isinstance(value, str) and value.strip().startswith(old):
            holder[key], moved = new + value.strip().removeprefix(old), True
    return moved


def _document(document: dict) -> bytes:
    return (json.dumps(document, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def _fill(plan: Plan, part: Part, found: Layout) -> None:
    for entry in part.files:
        if not managed_dir.is_managed(entry.path):
            raise BackupError(f"备份里有部署目录配置之外的文件: {entry.path}")
        data = entry.content
        names_paths = entry.path in (".env", managed_dir.EVENTS_CONFIG) or entry.setting == managed_dir.ROUTES
        if found.runtime == NATIVE and names_paths:
            data = _moved(entry.path, data, part.root, found.root)
        plan.files[entry.path] = data
    if ".env" not in plan.files:
        raise BackupError("备份里没有 .env")


def _keep_local(plan: Plan, present: dict[str, str], keep_machine: bool) -> None:
    kept = (*_INSTALLED, *(MACHINE[API] if keep_machine else ()))
    values = {name: present[name] for name in kept if name in present}
    plan.files[".env"] = merge_env(plan.files[".env"].decode("utf-8-sig"), values).encode("utf-8")
    if "U8CO_BRIDGE_URL" in values:
        _events_bridge(plan, values["U8CO_BRIDGE_URL"].rstrip("/"))


def _moved_accounts(plan: Plan, found: Layout, present: dict[str, str]) -> list[str]:
    """按账套分流的桥：还原后地址改变的账套。只有缺省桥地址改变时已在 differences 里。"""
    env = parse_env(plan.files[".env"].decode("utf-8-sig"))
    new = managed_dir.routed_urls(found, env, plan.files.get)
    old = managed_dir.routed_urls(found, present, managed_dir.reader(found))
    after, before = (one.get("U8CO_BRIDGE_URL", "").rstrip("/") for one in (env, present))
    kept = {*env.get("U8CO_ACCOUNTS", "").split(",")} & {*present.get("U8CO_ACCOUNTS", "").split(",")}
    changed = [(acc, new.get(acc, after), old.get(acc, before)) for acc in sorted(kept & {*new, *old})]
    return [f"与本机不同 账套 {acc} 的桥地址：备份 {to}，本机 {now}" for acc, to, now in changed if to != now]


def _events_bridge(plan: Plan, url: str) -> None:
    """保留本机桥地址时事件服务也用它，两个服务不能连到不同的 U8。"""
    data = plan.files.get(managed_dir.EVENTS_CONFIG)
    if data is None:
        return
    try:
        document = json.loads(data.decode("utf-8-sig"))
        if document["bridge"]["base_url"] == url:
            return
        document["bridge"]["base_url"] = url
    except (ValueError, KeyError, TypeError):
        raise BackupError("备份里的 events/config.json 不是合法的配置，保留本机桥地址时改不了它") from None
    plan.files[managed_dir.EVENTS_CONFIG] = _document(document)


def _keys(plan: Plan, found: Layout, env: dict[str, str]) -> None:
    """密钥文件要合规；备份时没有而设置指向它的，还原成空名单，否则服务启动不了。"""
    rel = managed_dir.FIXED["U8CO_KEYS_FILE"]
    keys = plan.files.get(rel)
    if keys is not None:
        try:
            parse_document(keys)
        except KeyFileError as exc:
            raise BackupError(f"备份里的密钥文件不合规: {exc}") from None
    elif "U8CO_KEYS_FILE" in managed_dir.file_settings(found, env):
        plan.files[rel] = managed_dir.EMPTY_KEYS
        plan.notes.append("备份中无调用方密钥文件：将还原为空名单，现有调用方密钥将失效，请使用 keys create 新建")


def _check(plan: Plan, found: Layout) -> None:
    """写之前核对密钥文件和共享密钥的格式，以及还原出的配置没有指向管理范围之外。"""
    env = parse_env(plan.files[".env"].decode("utf-8-sig"))
    _keys(plan, found, env)
    secret = plan.files.get(managed_dir.FIXED["U8CO_BRIDGE_SECRET_FILE"])
    if secret is not None:
        value = secret.decode("ascii", "replace").strip()
        if len(value) != 64 or set(value) - set("0123456789abcdef"):
            raise BackupError("备份中的桥共享密钥格式无效")
    plan.settings = managed_dir.settings_of(managed_dir.require_managed(found, env, plan.files.get))
