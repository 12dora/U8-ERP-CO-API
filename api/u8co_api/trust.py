"""信任配置：接受哪些发行者签发的令牌，以及从令牌的哪个声明读权限。

来源有两个，合并使用：
- U8CO_TRUST_FILE 指向的 JSON 数组，每项一个调用方（缺省路径 /config/u8co-trust.json，文件不存在时跳过；
  显式设置了但文件不存在则启动失败）。
- U8CO_OIDC_* 环境变量描述的单个发行者，适合只有一个身份提供方的部署。
按 (issuer, audience) 匹配令牌，同一对只能出现一次。
jwks_url 必须是 https；http 只允许本机回环地址，或该项显式写 allow_insecure_http: true（缺省 false）。
经营管理查询（/v1/co/mgmt/*）另用 mgmt_claim / mgmt_scope / mgmt_role：三者都没配的信任项不能调这些路由，写权限也不代替它。
可选的 accounts（账套号列表）是该信任项的静态账套上限：实际可用账套 = U8CO_ACCOUNTS ∩ 令牌账套声明 ∩ accounts。
不写 accounts 不加限制（与旧版一致）。
可选的 perm_evaluate（布尔，缺省 false）：只有为 true 的信任项能调 /v1/co/perm/evaluate、/v1/co/perm/check_operations（查别的操作员的权限）。
可选的 on_behalf_header（布尔，缺省 false）：为 true 的机器调用方代人调用时，审计的终端用户取 U8CO_USER_HEADER
头（同时记令牌 sub）；为 false 时令牌有 sub 就以 sub 为终端用户，头被忽略。
可选的 operators（{"allow": [...], "deny": [...]}，两个列表都可省略）：该调用方能用哪些 U8 登录操作员。操作员编码去首尾空白后
不分大小写比较；allow 为空或没写表示不限，deny 优先于 allow。只管请求里登录用的操作员（perm/evaluate 的 subject 不算），
与写入策略的操作员 allow / deny 是两层，互不合并。
可选的 stats（布尔，缺省 false）：只有为 true 的信任项能调 /v1/co/stats/*（调用统计，含全部调用系统和账套的计数）。
可选的 write_role / read_role / mgmt_role：提供方把应用权限放进列表时，按角色名授权；列表取自 roles_claim
（缺省 roles，嵌套的声明用点号路径，如 realm_access.roles）。声明、scope、角色任一命中即授权。
可选的 disabled（布尔，缺省 false）：为 true 的项不接受令牌，它的 name 和 (issuer, audience) 仍占用。
解析失败抛 TrustError，启动时的 load_trust、parse_entry 转成 SystemExit。文件的重读和修改见 trust_store。
"""

from __future__ import annotations

import json
import os
import re
import stat
from collections.abc import Mapping
from dataclasses import dataclass, replace

from u8co_api.caller_rules import OperatorRule, RuleError, is_name, parse_accounts, parse_flag, parse_operators
from u8co_api.file_store import StoreError
from u8co_api.jwks import KeySource, url_allowed
from u8co_api.private_file import NO_FOREIGN_WRITE, exposed
from u8co_api.winhost import default_path

DEFAULT_TRUST_FILE = default_path("/config/u8co-trust.json", "api", "config", "u8co-trust.json")
DEFAULT_WRITE_CLAIM = "u8co_write"
DEFAULT_READ_CLAIM = "u8co_read"
DEFAULT_ROLES_CLAIM = "roles"
SOURCE_FILE = "file"
SOURCE_ENV = "env"
ALGORITHMS = ("RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512")

_CLAIM = re.compile(r"[A-Za-z_][A-Za-z0-9_.:/-]{0,127}\Z")
_SCOPE = re.compile(r"[\x21-\x7e]{1,128}\Z")
_ROLE = re.compile(r"[^\x00-\x1f\x7f]{1,128}\Z")
_ROLE_KEYS = ("write_role", "read_role", "mgmt_role")
_KEYS = frozenset(
    {
        "name",
        "caller",
        "issuer",
        "audience",
        "jwks_url",
        "algorithms",
        "write_claim",
        "read_claim",
        "write_scope",
        "read_scope",
        "accounts_claim",
        "allow_insecure_http",
        "mgmt_claim",
        "mgmt_scope",
        "accounts",
        "perm_evaluate",
        "on_behalf_header",
        "operators",
        "stats",
        "account_ops",
        "disabled",
        "roles_claim",
        *_ROLE_KEYS,
    }
)
# 信任项接受的全部键。
FIELDS = _KEYS
_ENV = {
    "name": "U8CO_OIDC_NAME",
    "issuer": "U8CO_OIDC_ISSUER",
    "audience": "U8CO_OIDC_AUDIENCE",
    "jwks_url": "U8CO_OIDC_JWKS_URL",
    "algorithms": "U8CO_OIDC_ALGORITHMS",
    "write_claim": "U8CO_OIDC_WRITE_CLAIM",
    "read_claim": "U8CO_OIDC_READ_CLAIM",
    "write_scope": "U8CO_OIDC_WRITE_SCOPE",
    "read_scope": "U8CO_OIDC_READ_SCOPE",
    "accounts_claim": "U8CO_OIDC_ACCOUNTS_CLAIM",
    "allow_insecure_http": "U8CO_OIDC_ALLOW_INSECURE_HTTP",
    "mgmt_claim": "U8CO_OIDC_MGMT_CLAIM",
    "mgmt_scope": "U8CO_OIDC_MGMT_SCOPE",
    "write_role": "U8CO_OIDC_WRITE_ROLE",
    "read_role": "U8CO_OIDC_READ_ROLE",
    "mgmt_role": "U8CO_OIDC_MGMT_ROLE",
    "roles_claim": "U8CO_OIDC_ROLES_CLAIM",
}
# 环境变量与信任项里表示「开」的写法。
ENV_TRUE_VALUES = frozenset({"1", "true", "yes", "on"})


class TrustError(StoreError):
    """信任配置有问题。"""


@dataclass(frozen=True)
class TrustEntry:
    name: str
    issuer: str
    audience: str
    jwks_url: str = ""
    algorithms: tuple[str, ...] = ("RS256",)
    write_claim: str = DEFAULT_WRITE_CLAIM
    read_claim: str = DEFAULT_READ_CLAIM
    write_scope: str = ""
    read_scope: str = ""
    accounts_claim: str = ""
    allow_insecure_http: bool = False
    # 经营管理查询的声明和 scope；都为空表示该发行者的令牌一律不能查经营管理数据。
    mgmt_claim: str = ""
    mgmt_scope: str = ""
    # 静态账套上限；None 表示不限（只受 U8CO_ACCOUNTS 和令牌账套声明约束）。
    accounts: tuple[str, ...] | None = None
    # 能否调 perm/evaluate；代人调用时是否信任终端用户头。都只能在信任配置里打开。
    perm_evaluate: bool = False
    on_behalf_header: bool = False
    # 可用的 U8 操作员；None 表示不限。
    operators: OperatorRule | None = None
    # 能否查调用统计（stats/*）。只能在信任配置里打开。
    stats: bool = False
    # 能否调用账套维护路由（accounts/*）。只能在信任配置里打开，令牌声明不能授予。
    account_ops: bool = False
    # 按角色授权；角色名为空表示不按角色授这一项权限。
    write_role: str = ""
    read_role: str = ""
    mgmt_role: str = ""
    roles_claim: str = DEFAULT_ROLES_CLAIM
    disabled: bool = False
    # file 或 env（U8CO_OIDC_*，只读）。
    source: str = SOURCE_FILE

    @property
    def key_source(self) -> KeySource:
        if self.jwks_url:
            return KeySource(jwks_url=self.jwks_url, allow_insecure_http=self.allow_insecure_http)
        return KeySource(issuer=self.issuer, allow_insecure_http=self.allow_insecure_http)


def trust_path(env: Mapping[str, str]) -> str:
    return env.get("U8CO_TRUST_FILE", "").strip() or DEFAULT_TRUST_FILE


def load_trust(env: Mapping[str, str]) -> tuple[TrustEntry, ...]:
    try:
        found = (*_from_file(env), *env_entries(env))
        check_unique(found)
    except TrustError as exc:
        raise SystemExit(str(exc)) from None
    return found


def check_unique(entries: tuple[TrustEntry, ...]) -> None:
    seen: set[tuple[str, str]] = set()
    names: set[str] = set()
    for entry in entries:
        pair = (entry.issuer, entry.audience)
        if pair in seen:
            raise TrustError(f"信任配置的发行者与受众重复: {entry.name}", field="audience")
        seen.add(pair)
        # name 是只读例外 callers 认的身份，文件与环境变量合起来必须唯一；区分大小写。
        if entry.name in names:
            raise TrustError(f"信任配置的 name 重复: {entry.name}", field="name")
        names.add(entry.name)


def enabled(entries: tuple[TrustEntry, ...]) -> tuple[TrustEntry, ...]:
    return tuple(entry for entry in entries if not entry.disabled)


def _from_file(env: Mapping[str, str]) -> tuple[TrustEntry, ...]:
    path = trust_path(env)
    if not os.path.isfile(path):
        if env.get("U8CO_TRUST_FILE", "").strip():
            raise TrustError(f"U8CO_TRUST_FILE 指向的文件不存在: {path}")
        return ()
    return tuple(check_entry(row) for row in parse_rows(read_trust_file(path)[0], path))


def load_trust_file(path: str) -> tuple[TrustEntry, ...]:
    try:
        return tuple(check_entry(row) for row in parse_rows(read_trust_file(path)[0], path))
    except TrustError as exc:
        raise SystemExit(str(exc)) from None


def read_trust_file(path: str) -> tuple[bytes, str]:
    """读文件内容，返回（内容, 权限问题说明）。别的账户可写只提示，不拒绝使用。"""
    try:
        with open(path, "rb") as handle:
            content = handle.read()
            regular = stat.S_ISREG(os.fstat(handle.fileno()).st_mode)
            writable = regular and exposed(handle.fileno(), NO_FOREIGN_WRITE)
    except OSError as exc:
        raise TrustError(f"无法读取信任配置 {path}: {exc}", "file_error") from None
    problem = "信任配置文件对属组或其他账户可写，具备写权限的账户可添加自定义身份提供方；请收紧文件权限"
    return content, problem if writable else ""


def parse_rows(content: bytes, path: str) -> list:
    try:
        raw = json.loads(content.decode("utf-8-sig"))
    except (ValueError, RecursionError) as exc:
        raise TrustError(f"无法读取信任配置 {path}: {exc}") from None
    if not isinstance(raw, list):
        raise TrustError(f"信任配置必须是 JSON 数组: {path}")
    return raw


def env_entries(env: Mapping[str, str]) -> tuple[TrustEntry, ...]:
    if not env.get("U8CO_OIDC_ISSUER", "").strip():
        return ()
    item: dict[str, object] = {"name": "default"}
    for key, name in _ENV.items():
        value = env.get(name, "").strip()
        if value:
            item[key] = value
    if isinstance(item.get("algorithms"), str):
        item["algorithms"] = [part.strip() for part in str(item["algorithms"]).split(",") if part.strip()]
    if "allow_insecure_http" in item:
        item["allow_insecure_http"] = str(item["allow_insecure_http"]).lower() in ENV_TRUE_VALUES
    return (replace(check_entry(item), source=SOURCE_ENV),)


def parse_entry(item: object) -> TrustEntry:
    try:
        return check_entry(item)
    except TrustError as exc:
        raise SystemExit(str(exc)) from None


def check_entry(item: object) -> TrustEntry:
    """唯一的信任项校验：启动、重读和命令都用它。不合规则抛 TrustError。"""
    try:
        return _entry(item)
    except RuleError as exc:
        raise TrustError(str(exc), field=exc.field) from None


def _entry(item: object) -> TrustEntry:
    if not isinstance(item, dict):
        raise TrustError("信任配置的每一项必须是对象")
    unknown = sorted(set(item) - _KEYS)
    if unknown:
        raise TrustError(f"信任配置有未知字段: {', '.join(unknown)}", field=unknown[0])
    name = _name(item)
    where = f"信任配置 {name}"
    entry = TrustEntry(
        name=name,
        issuer=_text(item, "issuer", name),
        audience=_text(item, "audience", name),
        jwks_url=_optional(item, "jwks_url", name),
        algorithms=_algorithms(item.get("algorithms"), name),
        write_claim=_optional(item, "write_claim", name) or DEFAULT_WRITE_CLAIM,
        read_claim=_optional(item, "read_claim", name) or DEFAULT_READ_CLAIM,
        write_scope=_optional(item, "write_scope", name),
        read_scope=_optional(item, "read_scope", name),
        accounts_claim=_optional(item, "accounts_claim", name),
        allow_insecure_http=parse_flag(item, "allow_insecure_http", where),
        mgmt_claim=_optional(item, "mgmt_claim", name),
        mgmt_scope=_optional(item, "mgmt_scope", name),
        accounts=parse_accounts(item.get("accounts"), where),
        perm_evaluate=parse_flag(item, "perm_evaluate", where),
        on_behalf_header=parse_flag(item, "on_behalf_header", where),
        operators=parse_operators(item.get("operators"), where),
        stats=parse_flag(item, "stats", where),
        account_ops=parse_flag(item, "account_ops", where),
        write_role=_optional(item, "write_role", name),
        read_role=_optional(item, "read_role", name),
        mgmt_role=_optional(item, "mgmt_role", name),
        roles_claim=_optional(item, "roles_claim", name) or DEFAULT_ROLES_CLAIM,
        disabled=parse_flag(item, "disabled", where),
    )
    _check(entry)
    return entry


def _name(item: dict) -> str:
    # caller 是旧版调用方文件的字段名，照样接受。
    raw = item.get("name", item.get("caller"))
    if not isinstance(raw, str) or not is_name(raw.strip()):
        raise TrustError(f"信任配置的 name 无效: {raw!r}", field="name")
    return raw.strip()


def _text(item: dict, key: str, name: str) -> str:
    value = item.get(key)
    if not isinstance(value, str) or not value.strip():
        raise TrustError(f"信任配置 {name} 缺少 {key}", field=key)
    return value.strip()


def _optional(item: dict, key: str, name: str) -> str:
    value = item.get(key)
    if value is None:
        return ""
    if not isinstance(value, str):
        raise TrustError(f"信任配置 {name} 的 {key} 必须是字符串", field=key)
    return value.strip()


def _algorithms(raw: object, name: str) -> tuple[str, ...]:
    if raw is None:
        return ("RS256",)
    if not isinstance(raw, list) or not raw:
        raise TrustError(f"信任配置 {name} 的 algorithms 必须是非空数组", field="algorithms")
    found: list[str] = []
    for item in raw:
        if item not in ALGORITHMS:
            raise TrustError(f"信任配置 {name} 的算法不被支持: {item!r}", field="algorithms")
        if item not in found:
            found.append(item)
    return tuple(found)


def _check(entry: TrustEntry) -> None:
    if not entry.issuer.startswith("https://"):
        raise TrustError(f"发行者必须是 https URL: {entry.name}", field="issuer")
    if entry.jwks_url and not url_allowed(entry.jwks_url, entry.allow_insecure_http):
        message = f"jwks_url 必须是 https URL（http 仅限本机回环或 allow_insecure_http）: {entry.name}"
        raise TrustError(message, field="jwks_url")
    _check_claims(entry)
    _check_scopes(entry)
    _check_mgmt(entry)
    _check_roles(entry)


def _check_claims(entry: TrustEntry) -> None:
    for key in ("write_claim", "read_claim", "accounts_claim", "mgmt_claim", "roles_claim"):
        claim = getattr(entry, key)
        if claim and _CLAIM.fullmatch(claim) is None:
            raise TrustError(f"信任配置 {entry.name} 的声明名无效: {claim!r}", field=key)
    if entry.write_claim == entry.read_claim:
        raise TrustError(f"信任配置 {entry.name} 的读、写声明不能相同", field="read_claim")


def _check_scopes(entry: TrustEntry) -> None:
    for key in ("write_scope", "read_scope", "mgmt_scope"):
        scope = getattr(entry, key)
        if scope and _SCOPE.fullmatch(scope) is None:
            raise TrustError(f"信任配置 {entry.name} 的 scope 无效: {scope!r}", field=key)
    if entry.write_scope and entry.write_scope == entry.read_scope:
        raise TrustError(f"信任配置 {entry.name} 的读、写 scope 不能相同", field="read_scope")


def _check_mgmt(entry: TrustEntry) -> None:
    # 经营管理的声明、scope 必须独立于读写，否则读或写令牌会顺带获得经营管理权限。
    if entry.mgmt_claim and entry.mgmt_claim in (entry.write_claim, entry.read_claim, entry.accounts_claim):
        raise TrustError(f"信任配置 {entry.name} 的 mgmt_claim 不能与读、写或账套声明相同", field="mgmt_claim")
    if entry.mgmt_scope and entry.mgmt_scope in (entry.write_scope, entry.read_scope):
        raise TrustError(f"信任配置 {entry.name} 的 mgmt_scope 不能与读、写 scope 相同", field="mgmt_scope")


def _check_roles(entry: TrustEntry) -> None:
    for key in _ROLE_KEYS:
        role = getattr(entry, key)
        if role and _ROLE.fullmatch(role) is None:
            raise TrustError(f"信任配置 {entry.name} 的 {key} 无效: {role!r}", field=key)
    if entry.write_role and entry.write_role == entry.read_role:
        raise TrustError(f"信任配置 {entry.name} 的读、写角色不能相同", field="read_role")
    if entry.mgmt_role and entry.mgmt_role in (entry.write_role, entry.read_role):
        raise TrustError(f"信任配置 {entry.name} 的 mgmt_role 不能与读、写角色相同", field="mgmt_role")
