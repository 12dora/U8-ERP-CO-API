"""配置的 token、mgmt（含各账套登录）、身份绑定服务 person_proxy、http 各段的解析。"""

from __future__ import annotations

import re
from pathlib import Path

from u8co_mcp.config import (
    MGMT_ACCOUNTS_CLAIM_DEFAULT,
    MGMT_CLAIM_DEFAULT,
    MGMT_MAX_ACCOUNTS,
    USER_HEADER_DEFAULT,
    ConfigError,
    HttpConfig,
    MgmtAccount,
    MgmtConfig,
    PersonProxyConfig,
    TokenConfig,
)
from u8co_mcp.config_check import ACC_RE, check_keys, opt_path, text_value, url_value

_MGMT_KEYS = {"enabled", "claim", "scope", "accounts", "accounts_claim"}
_MGMT_ACC_KEYS = {"acc", "operator", "password_file"}
_PROXY_KEYS = {"url", "token_file", "timeout_s", "accounts"}
_HTTP_KEYS = {"enabled", "host", "port", "path", "user_header", "allowed_origins"}
# 令牌类型 → (允许的键, 必填的键)
_TOKEN_KEYS = {
    "client_credentials": (
        {"type", "token_url", "client_id", "client_secret_file", "scope"},
        {"token_url", "client_id", "client_secret_file"},
    ),
    "file": ({"type", "path"}, {"path"}),
    "env": ({"type", "name"}, {"name"}),
    # incoming：只用于 HTTP 方式，令牌取自每个请求的 Authorization: Bearer，本服务不持有任何客户端密钥。
    "incoming": ({"type"}, set()),
}
PROXY_MAX_ACCOUNTS = 12
_ENV_NAME = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*\Z")
# 与 API 信任配置的声明名规则一致。
_CLAIM = re.compile(r"^[A-Za-z_][A-Za-z0-9_.:/-]{0,127}\Z")
_HEADER = re.compile(r"^[A-Za-z][A-Za-z0-9-]{0,63}\Z")
_HTTP_PATH = re.compile(r"^/[A-Za-z0-9._~/-]{0,127}\Z")
_ORIGIN = re.compile(r"^https?://[A-Za-z0-9.-]+(?::\d{1,5})?\Z")


def parse_token(obj: object) -> TokenConfig:
    kind = obj.get("type") if isinstance(obj, dict) else None
    if kind not in _TOKEN_KEYS:
        raise ConfigError("token.type 必须是 client_credentials、file、env 或 incoming")
    allowed, required = _TOKEN_KEYS[kind]
    check_keys(obj, "token", allowed, required | {"type"})
    assert isinstance(obj, dict)
    if kind == "incoming":
        return TokenConfig(type=kind)
    if kind == "file":
        return TokenConfig(type=kind, path=opt_path(obj["path"], "token.path"))
    if kind == "env":
        name = text_value(obj["name"], "token.name")
        if not _ENV_NAME.match(name):
            raise ConfigError("token.name 必须是环境变量名")
        return TokenConfig(type=kind, name=name)
    scope = obj.get("scope", "")
    if not isinstance(scope, str):
        raise ConfigError("token.scope 必须是字符串")
    return TokenConfig(
        type=kind,
        token_url=url_value(obj["token_url"], "token.token_url", keep_slash=True),
        client_id=text_value(obj["client_id"], "token.client_id"),
        client_secret_file=opt_path(obj["client_secret_file"], "token.client_secret_file"),
        scope=scope.strip(),
    )


def parse_mgmt(obj: object, incoming: bool, proxy: PersonProxyConfig | None) -> MgmtConfig:
    """proxy：已解析的顶层 person_proxy。incoming 方式必须有，经营管理查询经它执行。"""
    if isinstance(obj, dict) and "person_proxy" in obj:
        raise ConfigError("mgmt.person_proxy 已移到顶层 person_proxy")
    check_keys(obj, "mgmt", _MGMT_KEYS, {"accounts"})
    assert isinstance(obj, dict)
    enabled = obj.get("enabled", True)
    if not isinstance(enabled, bool):
        raise ConfigError("mgmt.enabled 必须是 true 或 false")
    claim = text_value(obj.get("claim", MGMT_CLAIM_DEFAULT), "mgmt.claim")
    if not _CLAIM.match(claim):
        raise ConfigError("mgmt.claim 必须是令牌声明名（字母、数字、_ . : / -）")
    scope = "" if obj.get("scope") is None else text_value(obj["scope"], "mgmt.scope")
    if scope and not _CLAIM.match(scope):
        raise ConfigError("mgmt.scope 必须是一个 scope 值（字母、数字、_ . : / -，不含空格）")
    accounts_claim = obj.get("accounts_claim", MGMT_ACCOUNTS_CLAIM_DEFAULT)
    if not isinstance(accounts_claim, str) or (accounts_claim and not _CLAIM.match(accounts_claim)):
        raise ConfigError("mgmt.accounts_claim 必须是令牌声明名（字母、数字、_ . : / -），或空串表示不看")
    items = obj["accounts"]
    if not isinstance(items, list) or not 1 <= len(items) <= MGMT_MAX_ACCOUNTS:
        raise ConfigError(f"mgmt.accounts 必须是 1 到 {MGMT_MAX_ACCOUNTS} 个账套登录的数组")
    accounts = tuple(_parse_mgmt_account(item, f"mgmt.accounts.{index}", incoming) for index, item in enumerate(items))
    accs = [item.acc for item in accounts]
    if len(set(accs)) != len(accs):
        raise ConfigError("mgmt.accounts 里的账套不能重复")
    if incoming and proxy is None:
        raise ConfigError(
            "token.type 为 incoming 时配置 mgmt 必须同时配置顶层 person_proxy（身份绑定服务），不能用共用的 U8 登录"
        )
    return MgmtConfig(
        accounts=accounts,
        enabled=enabled,
        claim=claim,
        scope=scope,
        accounts_claim=accounts_claim,
        person_proxy=proxy,
    )


def _parse_mgmt_account(obj: object, where: str, incoming: bool) -> MgmtAccount:
    if incoming:
        # 多人共用的服务不能持有共用的 U8 登录：否则每个有经营管理权限的人都以同一个操作员看全部数据。
        if isinstance(obj, dict) and ("password_file" in obj or "operator" in obj):
            raise ConfigError(
                f"{where} 不能配置 operator、password_file：incoming 方式按调用者本人绑定的 U8 操作员查询，"
                "改配顶层 person_proxy"
            )
        check_keys(obj, where, {"acc"}, {"acc"})
    else:
        check_keys(obj, where, _MGMT_ACC_KEYS, _MGMT_ACC_KEYS)
    assert isinstance(obj, dict)
    acc = text_value(obj["acc"], f"{where}.acc")
    if not ACC_RE.match(acc):
        raise ConfigError(f"{where}.acc 必须是三位数字账套号")
    if incoming:
        return MgmtAccount(acc=acc)
    password_file = Path(text_value(obj["password_file"], f"{where}.password_file")).expanduser()
    return MgmtAccount(acc=acc, operator=text_value(obj["operator"], f"{where}.operator"), password_file=password_file)


def parse_person_proxy(obj: object, incoming: bool, proxy_opts: tuple[bool, float]) -> PersonProxyConfig | None:
    """顶层 person_proxy（身份绑定服务），只能和 incoming 一起用。proxy_opts：(allow_insecure_http, 缺省超时秒数)。"""
    if obj is None:
        return None
    if not incoming:
        raise ConfigError("person_proxy 只能在 token.type 为 incoming（HTTP 方式）时使用")
    check_keys(obj, "person_proxy", _PROXY_KEYS, {"url", "token_file"})
    assert isinstance(obj, dict)
    insecure, default_timeout = proxy_opts
    timeout = obj.get("timeout_s", default_timeout)
    if isinstance(timeout, bool) or not isinstance(timeout, (int, float)) or not 1 <= timeout <= 600:
        raise ConfigError("person_proxy.timeout_s 必须是 1 到 600 之间的数字（秒）")
    return PersonProxyConfig(
        url=url_value(obj["url"], "person_proxy.url", keep_slash=True, insecure=insecure),
        token_file=Path(text_value(obj["token_file"], "person_proxy.token_file")).expanduser(),
        timeout_s=float(timeout),
        accounts=_proxy_accounts(obj.get("accounts")),
    )


def _proxy_accounts(value: object) -> tuple[str, ...]:
    """通用读取工具可以查的账套：1 到 PROXY_MAX_ACCOUNTS 个不重复的三位账套号；不写表示不提供通用读取工具。"""
    if value is None:
        return ()
    if (
        not isinstance(value, list)
        or not 1 <= len(value) <= PROXY_MAX_ACCOUNTS
        or not all(isinstance(acc, str) and ACC_RE.match(acc) for acc in value)
    ):
        raise ConfigError(f"person_proxy.accounts 必须是 1 到 {PROXY_MAX_ACCOUNTS} 个三位数字账套号的数组")
    if len(set(value)) != len(value):
        raise ConfigError("person_proxy.accounts 里的账套不能重复")
    return tuple(value)


def parse_http(obj: object) -> HttpConfig:
    check_keys(obj, "http", _HTTP_KEYS, set())
    assert isinstance(obj, dict)
    enabled = obj.get("enabled", False)
    if not isinstance(enabled, bool):
        raise ConfigError("http.enabled 必须是 true 或 false")
    port = obj.get("port", 8095)
    if isinstance(port, bool) or not isinstance(port, int) or not 1 <= port <= 65535:
        raise ConfigError("http.port 必须是 1 到 65535 的整数")
    path = text_value(obj.get("path", "/mcp"), "http.path")
    if not _HTTP_PATH.match(path):
        raise ConfigError("http.path 必须以 / 开头，只含字母、数字和 ._~/-")
    header = text_value(obj.get("user_header", USER_HEADER_DEFAULT), "http.user_header")
    if not _HEADER.match(header):
        raise ConfigError("http.user_header 必须是 HTTP 头名（字母开头，只含字母、数字和 -）")
    origins = obj.get("allowed_origins", [])
    if not isinstance(origins, list) or not all(isinstance(o, str) and _ORIGIN.match(o) for o in origins):
        raise ConfigError("http.allowed_origins 必须是来源（如 https://chat.example.com）的数组")
    return HttpConfig(
        enabled=enabled,
        host=text_value(obj.get("host", "127.0.0.1"), "http.host"),
        port=port,
        path=path,
        user_header=header,
        allowed_origins=tuple(origins),
    )
