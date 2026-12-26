"""配置文件和本地密钥。

配置文件：环境变量 U8CO_MCP_CONFIG，缺省 ~/.config/u8co/mcp.json。配置文件本身不放密钥，只写密钥文件的路径。
密钥文件（客户端密钥、令牌文件、U8 口令文件）必须是普通文件，权限不能给同组和其他用户（chmod 600）。
U8 口令也可以放在环境变量 U8CO_MCP_PASSWORD 里，优先于 u8.password_file。
经营管理查询（mgmt，可选）：stdio 方式另配各账套的只读登录，每个账套的口令放在自己的口令文件里；
incoming 方式不能配共用登录，改由顶层 person_proxy（身份绑定服务）按调用者本人绑定的 U8 操作员查询。
HTTP 方式（http，可选）：多人共用的托管服务，令牌只能是 incoming（取自每个 HTTP 请求的 Bearer）。
incoming 方式提供指南、经营管理工具，以及 person_proxy.accounts 账套上的通用读取工具（经身份绑定服务以调用者
本人执行），u8 段可以省略；allow_insecure_http 也只能和 incoming 一起用。
"""

from __future__ import annotations

import json
import os
import stat
from dataclasses import dataclass
from datetime import tzinfo
from pathlib import Path

from u8co_mcp.zone import zone_of

CONFIG_ENV = "U8CO_MCP_CONFIG"
PASSWORD_ENV = "U8CO_MCP_PASSWORD"
CONFIG_DEFAULT = "~/.config/u8co/mcp.json"

_TOP_KEYS = {
    "base_url",
    "token",
    "u8",
    "read_only",
    "timeout_s",
    "long_timeout_s",
    "ca_file",
    "mgmt",
    "http",
    "allow_insecure_http",
    "identities",
    "person_proxy",
    "timezone",
}
_TOP_REQUIRED = {"base_url", "token"}
MGMT_CLAIM_DEFAULT = "u8co_mgmt"
MGMT_ACCOUNTS_CLAIM_DEFAULT = "u8co_accs"
# 一次经营管理请求、mgmt.accounts、person_proxy.accounts 的账套上限（同 API 一次请求可带的账套数）。
MAX_ACCOUNTS = 32
USER_HEADER_DEFAULT = "X-U8co-User"


class ConfigError(Exception):
    """配置或本地密钥不可用。消息里只有路径和键名，不含密钥内容。"""


@dataclass(frozen=True)
class TokenConfig:
    type: str
    token_url: str = ""
    client_id: str = ""
    client_secret_file: Path | None = None
    scope: str = ""
    path: Path | None = None
    name: str = ""


@dataclass(frozen=True)
class U8Config:
    acc: str
    operator: str
    year: str = ""
    password_file: Path | None = None
    # 身份名称（调用参数 as 选它）、说明、是否只读（只读身份不能调用写路由）。u8 段是默认身份，缺省名称 default。
    name: str = "default"
    label: str = ""
    read_only: bool = False


@dataclass(frozen=True)
class MgmtAccount:
    acc: str
    # incoming 方式（经身份绑定服务）下为空：不在本服务保存共用的 U8 登录。
    operator: str = ""
    password_file: Path | None = None


@dataclass(frozen=True)
class PersonProxyConfig:
    """身份绑定服务：按调用者令牌找到其本人绑定的 U8 操作员，以该操作员调 API（经营管理查询和通用读取）。"""

    url: str
    token_file: Path
    timeout_s: float = 90.0
    # 通用读取工具可以查的账套；为空时不提供通用读取工具。
    accounts: tuple[str, ...] = ()


@dataclass(frozen=True)
class MgmtConfig:
    """经营管理查询：enabled 且令牌带 claim 声明（值为 true）时才列出 u8_mgmt_* 工具；API 仍会自己校验。"""

    accounts: tuple[MgmtAccount, ...]
    enabled: bool = True
    claim: str = MGMT_CLAIM_DEFAULT
    # 可选：令牌的 scope 含这个值时也列出（对应 API 信任项的 mgmt_scope）；空串表示只看 claim。
    scope: str = ""
    # 令牌的账套声明名（对应 API 信任项的 accounts_claim）：没给 accounts 时只取声明里的账套，没有声明时一个也不取；空串表示不看。
    accounts_claim: str = MGMT_ACCOUNTS_CLAIM_DEFAULT
    # incoming 方式下即顶层 person_proxy（必填），其余方式为 None：经营管理调用一律经它以调用者本人的 U8 操作员执行。
    person_proxy: PersonProxyConfig | None = None

    def account(self, acc: str) -> MgmtAccount | None:
        return next((item for item in self.accounts if item.acc == acc), None)


@dataclass(frozen=True)
class HttpConfig:
    """HTTP 方式（MCP Streamable HTTP）。enabled 或命令行 --http 时启用；--host / --port 覆盖这里的值。"""

    enabled: bool = False
    host: str = "127.0.0.1"
    port: int = 8095
    path: str = "/mcp"
    # 终端用户标识头（令牌 sub 为 UUID 时带上，只用于 API 审计），与 API 的 U8CO_USER_HEADER 一致。
    user_header: str = USER_HEADER_DEFAULT
    # 允许的浏览器来源。请求带 Origin 头而不在这里时拒绝（防 DNS 重绑定）；服务端调用通常不带 Origin。
    allowed_origins: tuple[str, ...] = ()


@dataclass(frozen=True)
class Config:
    base_url: str
    token: TokenConfig
    # incoming 方式可以没有：不提供用 u8 段登录的通用工具。
    u8: U8Config | None
    read_only: bool = False
    timeout_s: float = 90.0
    # 长时操作（存货核算记账、期末处理，经过存货核算的月末结账）的超时，见 http.is_long_call。
    long_timeout_s: float = 1000.0
    ca_file: Path | None = None
    mgmt: MgmtConfig | None = None
    http: HttpConfig | None = None
    # u8 之外的其余 U8 身份（仅 stdio 方式）；u8 仍是默认身份。
    identities: tuple[U8Config, ...] = ()
    # 身份绑定服务，只用于 incoming 方式。
    person_proxy: PersonProxyConfig | None = None
    # 缺省登录日期按哪个时区取今天；None 为本机时区。
    timezone: tzinfo | None = None


def config_path() -> Path:
    return Path(os.environ.get(CONFIG_ENV) or CONFIG_DEFAULT).expanduser()


def load_config(path: Path | None = None) -> Config:
    target = path or config_path()
    try:
        text = target.read_text(encoding="utf-8")
    except FileNotFoundError:
        raise ConfigError(f"未找到配置文件 {target}（可用环境变量 {CONFIG_ENV} 指定）") from None
    except (OSError, UnicodeDecodeError):
        raise ConfigError(f"无法读取配置文件 {target}") from None
    try:
        data = json.loads(text)
    except json.JSONDecodeError:
        raise ConfigError(f"配置文件 {target} 不是合法的 JSON") from None
    return parse_config(data)


def parse_config(data: object) -> Config:
    # 各段解析模块从本模块取数据类和 ConfigError，所以在函数内导入，避免循环导入。
    from u8co_mcp.config_check import check_keys, opt_path, timeout_value, url_value
    from u8co_mcp.config_sections import parse_http, parse_mgmt, parse_person_proxy, parse_token
    from u8co_mcp.config_u8 import parse_identities, parse_u8_section

    check_keys(data, "配置", _TOP_KEYS, _TOP_REQUIRED)
    assert isinstance(data, dict)
    read_only = data.get("read_only", False)
    if not isinstance(read_only, bool):
        raise ConfigError("read_only 必须是 true 或 false")
    timeout_s = timeout_value(data.get("timeout_s", 90))
    token = parse_token(data["token"])
    insecure = _insecure(data, token)
    incoming = token.type == "incoming"
    proxy = parse_person_proxy(data.get("person_proxy"), incoming, (insecure, timeout_s))
    mgmt = None
    if data.get("mgmt") is not None:
        mgmt = parse_mgmt(data["mgmt"], incoming, proxy)
    u8 = parse_u8_section(data, token)
    return Config(
        base_url=url_value(data["base_url"], "base_url", insecure=insecure),
        token=token,
        u8=u8,
        identities=parse_identities(data, token, u8),
        read_only=read_only,
        timeout_s=timeout_s,
        long_timeout_s=_long_timeout(data.get("long_timeout_s"), timeout_s),
        ca_file=opt_path(data.get("ca_file"), "ca_file"),
        mgmt=mgmt,
        http=parse_http(data["http"]) if data.get("http") is not None else None,
        person_proxy=proxy,
        timezone=_timezone(data.get("timezone")),
    )


def _timezone(value: object) -> tzinfo | None:
    if value is None:
        return None
    if not isinstance(value, str):
        raise ConfigError("timezone 必须是字符串")
    try:
        return zone_of(value.strip())
    except ValueError as exc:
        raise ConfigError(f"timezone {exc}") from None


def _insecure(data: dict, token: TokenConfig) -> bool:
    insecure = data.get("allow_insecure_http", False)
    if not isinstance(insecure, bool):
        raise ConfigError("allow_insecure_http 必须是 true 或 false")
    if insecure and token.type != "incoming":
        # 只有托管的 HTTP 方式（与 API 同在一个容器网络）才需要；本机的机器令牌不能走明文 http。
        raise ConfigError("allow_insecure_http 仅在 token.type 为 incoming（HTTP 方式）时可用")
    return insecure


def _long_timeout(value: object, timeout_s: float) -> float:
    # 桥对长时操作最多等 iaCommandSeconds（上限 7200）+ 60 秒，所以上限放到 7300。不写时取 1000 与 timeout_s 中较大的。
    if value is None:
        return max(1000.0, timeout_s)
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not timeout_s <= value <= 7300:
        raise ConfigError("long_timeout_s 必须是不小于 timeout_s、不大于 7300 的数字（秒）")
    return float(value)


def read_secret_file(path: Path | None, what: str) -> str:
    """读一个本地密钥文件：必须是普通文件、权限 600，内容去掉首尾空白后不能为空。"""
    if path is None:
        raise ConfigError(f"尚未配置{what}文件")
    try:
        mode = os.stat(path).st_mode
    except OSError:
        raise ConfigError(f"未找到{what}文件 {path}") from None
    if not stat.S_ISREG(mode):
        raise ConfigError(f"{what}文件 {path} 不是普通文件")
    if os.name != "nt" and mode & 0o077:
        raise ConfigError(f"{what}文件 {path} 权限过宽，请 chmod 600")
    try:
        text = path.read_text(encoding="utf-8").strip()
    except (OSError, UnicodeDecodeError):
        raise ConfigError(f"无法读取{what}文件 {path}") from None
    if not text:
        raise ConfigError(f"{what}文件 {path} 是空的")
    return text


def read_password(u8: U8Config, use_env: bool = True) -> str:
    """环境变量 U8CO_MCP_PASSWORD 只给默认身份（u8 段）用；其余身份调用时传 use_env=False。"""
    value = os.environ.get(PASSWORD_ENV, "") if use_env else ""
    if value:
        return value
    if u8.password_file is None and not use_env:
        raise ConfigError(f"身份 {u8.name} 未配置 password_file")
    if u8.password_file is None:
        raise ConfigError(f"未提供 U8 口令：请设置环境变量 {PASSWORD_ENV} 或配置 u8.password_file")
    return read_secret_file(u8.password_file, " U8 口令")
