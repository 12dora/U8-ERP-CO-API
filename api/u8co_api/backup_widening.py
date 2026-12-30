"""还原前核对：换成备份里的配置后哪些限制变宽了（密钥、信任项、账套、写入策略、监听地址、接口开关、HTTPS、事件推送地址、compose.yml、compose.override.yml）。

Linux 的还原直接调用 for_linux；Windows 的 restore-config.ps1 经 `u8co-api restore-review` 从标准输入传两份配置。
一份配置是 {"env": {环境变量}, "keys": 文本|null, "trust": 文本|null, "policy": 文本|null, "compose": 文本|null,
"compose_override": 文本|null, "events": events/config.json 的文本|null}。
"""

from __future__ import annotations

import json
import sys
from collections.abc import Mapping, Sequence
from datetime import datetime, timezone
from urllib.parse import urlsplit

from u8co_api import managed_dir
from u8co_api.caller_keys_file import ACTIVE, KeyFileError, parse_document, parse_entries
from u8co_api.caller_rules import OperatorRule
from u8co_api.config import DEFAULT_API_HOST, flag_of
from u8co_api.setup_dir import Layout, parse_env, read_env
from u8co_api.trust import TrustError, check_entry, parse_rows
from u8co_api.write_policy_diff import differences
from u8co_api.write_policy_manage import Refused, snapshot_of
from u8co_api.write_policy_parse import OPEN_DOCUMENT, Snapshot

_KEY_FLAGS = ("read", "write", "mgmt", "perm_evaluate", "stats", "account_ops", "on_behalf_header")
_TRUST_FLAGS = ("perm_evaluate", "stats", "account_ops", "on_behalf_header", "allow_insecure_http")
# 决定接受哪些令牌、从哪里取权限的字段。
_TRUST_CHECKS = (
    "issuer audience jwks_url algorithms write_claim read_claim write_scope read_scope accounts_claim "
    "mgmt_claim mgmt_scope write_role read_role mgmt_role roles_claim"
).split()
_LABELS = {
    "read": "读",
    "write": "写",
    "mgmt": "经营管理查询",
    "perm_evaluate": "查他人权限",
    "stats": "调用统计",
    "account_ops": "账套维护",
    "on_behalf_header": "代人调用",
    "allow_insecure_http": "允许 http 取公钥",
}
_LOOPBACK = ("127.0.0.1", "::1", "[::1]", "localhost")
_FILE_SETTINGS = {"keys": "U8CO_KEYS_FILE", "trust": "U8CO_TRUST_FILE", "policy": "U8CO_WRITE_POLICY_FILE"}


def widening(old: Mapping, new: Mapping) -> list[str]:
    """new 比 old 放宽的各项，每项一句话。"""
    found = _accounts(old["env"], new["env"]) + _settings(old["env"], new["env"])
    found += _keys(old.get("keys"), new.get("keys")) + _trust(old.get("trust"), new.get("trust"))
    found += _policy(old, new) + _push(old.get("events"), new.get("events"))
    if new.get("compose") and old.get("compose") and new["compose"] != old["compose"]:
        found.append("compose.yml 与当前配置不同，还原后以备份为准（可能变更端口、挂载和运行账户）")
    if new.get("compose_override") is not None and new["compose_override"] != old.get("compose_override"):
        found.append("compose.override.yml 与当前配置不同，还原后以备份为准（可能变更端口、挂载和运行账户）")
    return found


def _split(env: Mapping[str, str], name: str) -> set[str]:
    return {item.strip() for item in env.get(name, "").split(",") if item.strip()}


def _accounts(old: Mapping[str, str], new: Mapping[str, str]) -> list[str]:
    before, after = _split(old, "U8CO_ACCOUNTS"), _split(new, "U8CO_ACCOUNTS")
    locked, unlocked = _split(old, "U8CO_READONLY_ACCOUNTS"), _split(new, "U8CO_READONLY_ACCOUNTS")
    found = [f"账套 {acc} 加入可访问名单" + ("（只读）" if acc in unlocked else "（可写）") for acc in sorted(after - before)]
    return found + [f"账套 {acc} 由只读变为可写" for acc in sorted(after & before & locked - unlocked)]


def _settings(old: Mapping[str, str], new: Mapping[str, str]) -> list[str]:
    found = []
    name = "U8CO_READONLY_EXCEPTIONS"
    if new.get(name) and new[name] != old.get(name):
        found.append("只读账套的例外放行与当前配置不同")
    # 没有 issuer 时这组变量不起作用；去掉一项（如账套声明）也可能放宽，两边的变量都比较。
    names = {key for key in (*old, *new) if key.startswith("U8CO_OIDC_")}
    oidc = [key for key in names if (new.get(key) or "") != (old.get(key) or "")]
    if oidc and new.get("U8CO_OIDC_ISSUER"):
        found.append("环境变量定义的 OIDC 信任项与当前配置不同: " + "、".join(sorted(oidc)))
    if new.get("U8CO_ACCOUNT_OPS_SECRET_FILE") and not old.get("U8CO_ACCOUNT_OPS_SECRET_FILE"):
        found.append("账套维护接口将启用")
    if _enabled(new) and not _enabled(old):
        found.append("接口由停用变为启用（U8CO_ENABLED）")
    if _https(old) and not _https(new):
        found.append("不再使用 HTTPS，口令和单据内容在网络上明文传输")
    return found + _listening(old, new)


def _enabled(env: Mapping[str, str]) -> bool:
    return flag_of(env.get("U8CO_ENABLED") or "", True)


def _https(env: Mapping[str, str]) -> bool:
    return bool(env.get("U8CO_TLS_CERT_FILE") and env.get("U8CO_TLS_KEY_FILE"))


def _listening(old: Mapping[str, str], new: Mapping[str, str]) -> list[str]:
    found = []
    for name, default in (("U8CO_PUBLISH", ""), ("U8CO_API_HOST", DEFAULT_API_HOST)):
        before, after = old.get(name) or default, new.get(name) or default
        host = after.rpartition(":")[0] if name == "U8CO_PUBLISH" else after
        if after != before and host not in _LOOPBACK:
            found.append(f"监听地址 {name} 由 {before or '（未设置）'} 改为 {after or '（未设置）'}")
    return found


def _wider(old: tuple[str, ...] | None, new: tuple[str, ...] | None) -> bool:
    # None 表示不限。
    return old is not None and (new is None or bool(set(new) - set(old)))


def _looser(old: OperatorRule | None, new: OperatorRule | None) -> bool:
    old, new = old or OperatorRule(), new or OperatorRule()
    return bool(old.deny - new.deny) or bool(old.allow and (not new.allow or new.allow - old.allow))


def _gained(before: object, after: object, flags: Sequence[str]) -> list[str]:
    found = [_LABELS[name] for name in flags if getattr(after, name) and not getattr(before, name)]
    if _wider(before.accounts, after.accounts):
        found.append("账套")
    if _looser(before.operators, after.operators):
        found.append("操作员")
    return found


def _key_gained(before, after) -> list[str]:
    found = _gained(before, after, _KEY_FLAGS)
    old, new = before.networks, after.networks
    if old is not None and (
        new is None or any(not any(n.version == o.version and n.subnet_of(o) for o in old) for n in new)
    ):
        found.append("来源地址")
    if before.expires_at is not None and (after.expires_at is None or after.expires_at > before.expires_at):
        found.append("有效期")
    return found


def _key_entries(text: str | None) -> tuple:
    if not text:
        return ()
    try:
        return parse_entries(parse_document(text.encode("utf-8")))
    except KeyFileError:
        return ()


def _keys(old_text: str | None, new_text: str | None) -> list[str]:
    now = datetime.now(timezone.utc)
    old = {entry.id: entry for entry in _key_entries(old_text)}
    found = []
    for entry in _key_entries(new_text):
        if entry.state(now) != ACTIVE:
            continue
        before, name = old.get(entry.id), f"调用方密钥 {entry.name}（{entry.id}）"
        if before is None:
            found.append(f"{name}不在当前名单中，还原后将启用")
        elif before.state(now) != ACTIVE:
            found.append(f"{name}当前已停用或到期，还原后将重新启用")
        elif before.digest != entry.digest:
            found.append(f"{name}换回备份里的值，换发前的旧密钥重新可用")
        elif gained := _key_gained(before, entry):
            found.append(f"{name}权限变宽: " + "、".join(gained))
    return found


def _trust_entries(text: str | None) -> tuple:
    if not text:
        return ()
    try:
        return tuple(check_entry(row) for row in parse_rows(text.encode("utf-8"), "信任配置"))
    except TrustError:
        return ()


def _trust(old_text: str | None, new_text: str | None) -> list[str]:
    old = {entry.name: entry for entry in _trust_entries(old_text)}
    found = []
    for entry in _trust_entries(new_text):
        if entry.disabled:
            continue
        before, name = old.get(entry.name), f"信任项 {entry.name} "
        if before is None or before.disabled:
            found.append(name + "当前不接受令牌，还原后将接受")
            continue
        gained = _gained(before, entry, _TRUST_FLAGS)
        if any(getattr(before, field) != getattr(entry, field) for field in _TRUST_CHECKS):
            gained.append("认证和授权条件")
        if gained:
            found.append(name + "权限变宽或条件改变: " + "、".join(gained))
    return found


def _snapshot(state: Mapping) -> Snapshot | None:
    """生效的写入策略；没启用时等同全部放行，启用而文件缺失或无效时为 None（全部拒绝）。"""
    if not state["env"].get("U8CO_WRITE_POLICY_FILE"):
        return snapshot_of(OPEN_DOCUMENT)
    try:
        return snapshot_of(state.get("policy") or "")
    except Refused:
        return None


def _policy(old: Mapping, new: Mapping) -> list[str]:
    after = _snapshot(new)
    if after is None:
        return []
    wider = [item["text"] for item in differences(_snapshot(old), after) if item["widens"]]
    if not new["env"].get("U8CO_WRITE_POLICY_FILE"):
        return ["写入策略不再启用，全部写入放行"] if wider else []
    return ["写入策略: " + text for text in wider]


def _push_url(text: str | None) -> str:
    push = managed_dir.push_settings(text.encode("utf-8") if text else None) or {}
    return str(push.get("url") or "")


def _shown(url: str) -> str:
    """提示里的地址只到主机和端口：路径、查询串和账号部分可能带令牌。"""
    try:
        parts = urlsplit(url)
    except ValueError:
        return "（地址格式无效）"
    return f"{parts.scheme}://{parts.netloc.rpartition('@')[2]}"


def _push(old_text: str | None, new_text: str | None) -> list[str]:
    url = _push_url(new_text)
    if not url or url == _push_url(old_text):
        return []
    return [f"事件推送地址与当前配置不同，单据内容将发往 {_shown(url)}"]


def for_linux(found: Layout, files: Mapping[str, bytes]) -> list[str]:
    """部署目录现有的配置与还原后的配置 files（整套）相比放宽的各项。"""
    old = _state(found, read_env(found), managed_dir.reader(found))
    new = parse_env(files[".env"].decode("utf-8-sig", "replace"))
    return widening(old, _state(found, new, files.get))


def _state(found: Layout, env: Mapping[str, str], read: managed_dir.Read) -> dict:
    paths = managed_dir.file_settings(found, env)
    state: dict = {
        "env": dict(env),
        "compose": _text(read, "compose.yml"),
        "compose_override": _text(read, managed_dir.COMPOSE_OVERRIDE),
        "events": _text(read, managed_dir.EVENTS_CONFIG),
    }
    for key, setting in _FILE_SETTINGS.items():
        rel = managed_dir.relative(found, paths[setting]) if setting in paths else None
        state[key] = _text(read, rel) if rel and managed_dir.is_managed(rel) else None
    return state


def _text(read: managed_dir.Read, rel: str) -> str | None:
    data = read(rel)
    return None if data is None else data.decode("utf-8-sig", "replace")


def main(argv: list[str]) -> int:
    """从标准输入读 {"current": 配置, "new": 配置}，输出一行 {"ok": true, "widening": [...]}。"""
    if argv:
        print("用法: u8co-api restore-review < 两份配置的 JSON", file=sys.stderr)
        return 2
    try:
        document = json.loads(sys.stdin.buffer.read().decode("utf-8-sig"))
        found = widening(document["current"], document["new"])
    except (ValueError, KeyError, TypeError, AttributeError):
        print("输入不是两份配置的 JSON", file=sys.stderr)
        return 1
    print(json.dumps({"ok": True, "widening": found}, ensure_ascii=True))
    return 0
