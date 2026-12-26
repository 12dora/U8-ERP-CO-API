"""进程配置。全部来自环境变量；共享密钥只从文件读，不进镜像、不进命令行。

桥地址和密钥没有缺省值。缺任何一项时服务照常启动，/v1/co 返回 503 unavailable。
账套白名单缺省为空，此时每个业务调用都返回 403 account_not_allowed。
U8CO_READONLY_ACCOUNTS 列出只开放读取的账套（必须都在 U8CO_ACCOUNTS 里），这些账套的写路由一律 403 account_read_only。
U8CO_READONLY_EXCEPTIONS 是 JSON 数组，按账套、操作员或调用系统逐项开放只读账套上的写操作（见 readonly_exceptions）。
可选的 U8CO_BRIDGE_ROUTES_FILE 让指定账套走另一个桥；这个文件有任何问题进程都起不来。
调用统计的 U8CO_STATS_* 见 co_stats_config。
可选的 U8CO_DOCS_URL 是文档站点根地址：设了时 /v1/openapi.json 的文档链接换成绝对地址（离线导出仍是相对地址）。
"""

from __future__ import annotations

import json
import logging
import os
import re
from collections.abc import Callable
from dataclasses import dataclass, field
from datetime import timedelta, timezone, tzinfo
from urllib.parse import SplitResult, urlsplit
from zoneinfo import ZoneInfo

from u8co_api.calllog_files import DEFAULT_RETENTION_DAYS, parse_audit_dir, parse_retention
from u8co_api.co_ic_map import IcMap, load_ic_map  # 公司间对照
from u8co_api.co_line_cap import parse_max_lines  # 单据表体行数上限校验
from u8co_api.co_mgmt_bs_lines import DEFAULT_BS_LINES, BsLines, load_bs_lines  # 经营管理资产负债表行定义
from u8co_api.co_mgmt_lines import DEFAULT_LINES, MgmtLines, load_mgmt_lines  # 经营管理利润表行定义
from u8co_api.co_stats_config import StatsConfig, load_stats_config  # 调用统计
from u8co_api.jwks import HTTP_SCHEMES
from u8co_api.private_file import private_enough
from u8co_api.readonly_exceptions import ReadOnlyException, parse_exceptions
from u8co_api.tls import TlsSettings, load_tls
from u8co_api.trust import ENV_TRUE_VALUES, TrustEntry, load_trust, trust_path

_HEX_SECRET = re.compile(r"^[0-9a-f]{64}\Z")
_ACCOUNT = re.compile(r"^[0-9]{3}\Z")
_OFFSET = re.compile(r"^([+-])([0-9]{2}):([0-9]{2})\Z")
_HEADER = re.compile(r"^[A-Za-z][A-Za-z0-9-]{0,63}\Z")
_AUDIT_TARGETS = ("stdout", "stderr", "off")
_ROUTES_LIMIT = 65536
_ROUTE_REQUIRED = frozenset(("accounts", "url", "secret_file"))
_ROUTE_KEYS = _ROUTE_REQUIRED | {"timeout"}

DEFAULT_TIMEZONE = "+08:00"
DEFAULT_USER_HEADER = "X-U8co-User"
# 监听地址 U8CO_API_HOST 没设时的值。
DEFAULT_API_HOST = "0.0.0.0"
# 配置文件里的相对文件名以这个目录为准（Windows 服务传入运行目录）；没设时按工作目录。
RUNTIME_ROOT = "U8CO_RUNTIME_ROOT"


def flag_of(raw: str, default: bool) -> bool:
    text = raw.strip().lower()
    return text in ENV_TRUE_VALUES if text else default


def _flag(name: str, default: bool) -> bool:
    return flag_of(os.environ.get(name, ""), default)


def allow_mixed_return_invoices() -> bool:
    """是否允许蓝字销售发票并入退货行及多来源红字发票（与桥 allowMixedReturnInvoices 对应，缺省关闭）。"""
    return _flag("U8CO_ALLOW_MIXED_RETURN_INVOICES", False)


def _env_str(name: str, default: str = "") -> str:
    raw = os.environ.get(name)
    if raw is None or raw.strip() == "":
        return default
    return raw.strip()


def _co_int(name: str, default: int) -> int:
    # 解析不了记成 0，由 configured 判为未配置，不让进程起不来。
    raw = os.environ.get(name, "").strip()
    if raw == "":
        return default
    try:
        return int(raw)
    except ValueError:
        return 0


def bridge_url_problem(parts: SplitResult) -> str:
    """CO 桥地址（去掉结尾 / 后拆分）不合规的原因，合规返回空串。端口由调用方另查。"""
    if parts.scheme not in HTTP_SCHEMES or not parts.hostname:
        return "base_url 必须以 http:// 或 https:// 开头并带主机名"
    if parts.path != "/u8co" or parts.query or parts.fragment:
        return "base_url 的路径必须是 /u8co，不能带查询串"
    return ""


def bridge_url_error(url: str) -> str:
    """CO 桥地址（去掉结尾 /）的完整核对：不合规的原因，合规返回空串。"""
    # urlsplit 会悄悄去掉换行和制表符，实际使用的却是原文。
    if _has_blank(url):
        return "base_url 不能带空白或控制字符"
    try:
        parts = urlsplit(url)
        return bridge_url_problem(parts) or ("" if _port_ok(parts) else "base_url 的端口要在 1 到 65535 之间")
    except ValueError:
        return "base_url 不是合法的地址"


def _has_blank(value: str) -> bool:
    return any(char.isspace() or ord(char) < 32 or ord(char) == 127 for char in value)


def _url_ok(value: str) -> bool:
    return not bridge_url_error(value.rstrip("/"))


def _port_ok(parts) -> bool:
    try:
        port = parts.port
    except ValueError:
        return False
    if port is None:
        return True
    return 1 <= port <= 65535


def parse_docs_url(raw: str) -> str:
    """文档站点根地址（U8CO_DOCS_URL），规整为以 / 结尾；空为不设。不是 http(s) 地址时进程起不来。"""
    value = raw.strip()
    if not value:
        return ""
    if not http_url_ok(value) or urlsplit(value).query:
        raise SystemExit(f"U8CO_DOCS_URL 必须是不带账号口令、查询和锚点的 http(s) 地址: {raw!r}")
    return value.rstrip("/") + "/"


def http_url_ok(value: str) -> bool:
    """带主机名的 http(s) 地址，不带账号口令和锚点，端口合法；查询串由调用方决定收不收。"""
    # 地址按原文使用（文档地址还写进单行的说明里），而 urlsplit 会悄悄去掉换行和制表符。
    if _has_blank(value):
        return False
    try:
        parts = urlsplit(value)
    except ValueError:
        return False
    if parts.scheme not in HTTP_SCHEMES or not parts.hostname or parts.fragment:
        return False
    return parts.username is None and parts.password is None and _port_ok(parts)


def _limits_ok(timeout: int, concurrency: int, rpm: int, callers: int) -> bool:
    return timeout >= 80 and concurrency >= 1 and rpm >= 1 and callers >= 1


def parse_accounts(raw: str, name: str = "U8CO_ACCOUNTS") -> tuple[str, ...]:
    found: list[str] = []
    for item in raw.split(","):
        token = item.strip()
        if not token:
            continue
        if _ACCOUNT.fullmatch(token) is None:
            raise SystemExit(f"{name} 里的账套号必须是三位数字: {token!r}")
        if token not in found:
            found.append(token)
    return tuple(found)


def parse_read_only(raw: str, accounts: tuple[str, ...]) -> tuple[str, ...]:
    """只读账套：格式同 U8CO_ACCOUNTS；列出的账套不在 U8CO_ACCOUNTS 里时进程起不来。"""
    found = parse_accounts(raw, "U8CO_READONLY_ACCOUNTS")
    outside = [acc for acc in found if acc not in accounts]
    if outside:
        raise SystemExit(f"U8CO_READONLY_ACCOUNTS 里的账套 {outside[0]} 不在 U8CO_ACCOUNTS 里")
    return found


def zone_of(raw: str) -> tzinfo:
    """解析时区写法，无法识别时抛 ValueError。IANA 时区按日期取偏移（含夏令时）。

    与 events/u8co_events/zone.py、mcp/u8co_mcp/zone.py 三处镜像，共用 zone_vectors.json 核对。
    """
    match = _OFFSET.fullmatch(raw)
    if match is None:
        try:
            return ZoneInfo(raw)
        except (KeyError, ValueError, OSError):
            raise ValueError(f"必须是 +HH:MM、-HH:MM 或 IANA 时区名（时区名需要时区数据 tzdata）: {raw!r}") from None
    sign, hours, minutes = match.groups()
    if int(hours) > 14 or int(minutes) > 59:
        raise ValueError(f"的时区偏移超出范围: {raw!r}")
    delta = timedelta(hours=int(hours), minutes=int(minutes))
    return timezone(-delta if sign == "-" else delta)


def parse_zone(raw: str) -> tzinfo:
    """U8CO_TIMEZONE；写法不对时进程起不来。"""
    try:
        return zone_of(raw)
    except ValueError as exc:
        raise SystemExit(f"U8CO_TIMEZONE {exc}") from None


def _audit_target(raw: str) -> str:
    if raw in _AUDIT_TARGETS or os.path.isabs(raw):
        return raw
    raise SystemExit("U8CO_AUDIT_LOG 只能是 stdout、stderr、off 或绝对路径")


def _user_header(raw: str) -> str:
    if _HEADER.fullmatch(raw) is None:
        raise SystemExit(f"U8CO_USER_HEADER 不是合法的请求头名: {raw!r}")
    return raw


def parse_leeway(raw: str) -> int:
    try:
        value = int(raw)
    except ValueError as exc:
        raise SystemExit("U8CO_JWT_LEEWAY 必须是 0 到 300 的整数") from exc
    if not 0 <= value <= 300:
        raise SystemExit("U8CO_JWT_LEEWAY 必须是 0 到 300 的整数")
    return value


def read_secret_file(path: str) -> str:
    """读共享密钥文件。读不到、格式不对或权限过宽时返回空串，服务按未配置处理。"""
    if not path:
        return ""
    value, problem = _read_secret(path)
    if problem:
        logging.getLogger("u8co.api").warning("U8CO_BRIDGE_SECRET_FILE %s，按未配置处理", problem)
        return ""
    return value


def _read_secret(path: str) -> tuple[str, str]:
    # 返回（密钥，问题说明）。问题说明不含文件内容。缺省桥与分流桥共用同一套检查。
    try:
        with open(path, encoding="ascii") as handle:
            if not private_enough(path, handle.fileno()):
                return "", "对属组或其他用户可读写（应为 0400 或 0600）"
            value = handle.read(200).strip()
    except (OSError, UnicodeDecodeError):
        return "", "无法读取指向的文件"
    if _HEX_SECRET.fullmatch(value) is None:
        return "", "的内容必须是 64 位小写十六进制"
    return value, ""


@dataclass(frozen=True)
class BridgeRoute:
    """按账套分流的一个桥（U8CO_BRIDGE_ROUTES_FILE 里的一项）。timeout 为 0 时沿用 U8CO_BRIDGE_TIMEOUT。"""

    accounts: tuple[str, ...]
    url: str
    secret: str = field(default="", repr=False)
    timeout: int = 0


def load_bridge_routes(path: str, allowed: tuple[str, ...]) -> tuple[BridgeRoute, ...]:
    """读分流文件并严格校验，任何问题都让进程起不来（不会悄悄退回缺省桥）。没设路径时返回空元组。"""
    return parse_bridge_routes(_routes_text(path), allowed, _route_secret) if path else ()


def parse_bridge_routes(
    text: str, allowed: tuple[str, ...], secret_of: Callable[[str, str], str]
) -> tuple[BridgeRoute, ...]:
    """secret_of(哪一条, secret_file 的值) 给出 BridgeRoute.secret。"""
    data = _routes_json(text)
    if not isinstance(data, dict) or set(data) != {"routes"} or not isinstance(data["routes"], list):
        raise _routes_error('顶层必须是只含 "routes" 列表的对象')
    found: list[BridgeRoute] = []
    seen: set[str] = set()
    for index, raw in enumerate(data["routes"]):
        route = _route(f"routes[{index}]", raw, allowed, secret_of)
        again = sorted(seen.intersection(route.accounts))
        if again:
            raise _routes_error(f"账套 {again[0]} 出现在多条路由里")
        seen.update(route.accounts)
        found.append(route)
    return tuple(found)


def _routes_error(message: str) -> SystemExit:
    return SystemExit(f"U8CO_BRIDGE_ROUTES_FILE: {message}")


def _routes_text(path: str) -> str:
    try:
        with open(path, encoding="utf-8") as handle:
            return handle.read(_ROUTES_LIMIT + 1)
    except (OSError, UnicodeDecodeError) as exc:
        raise _routes_error("无法读取文件") from exc


def _routes_json(text: str) -> object:
    if len(text) > _ROUTES_LIMIT:
        raise _routes_error("文件超过 64 KiB")
    try:
        return json.loads(text)
    except json.JSONDecodeError as exc:
        raise _routes_error(f"不是合法的 JSON（第 {exc.lineno} 行）") from exc


def _route(
    where: str, raw: object, allowed: tuple[str, ...], secret_of: Callable[[str, str], str]
) -> BridgeRoute:
    if not isinstance(raw, dict):
        raise _routes_error(f"{where} 必须是对象")
    unknown = sorted(set(raw) - _ROUTE_KEYS)
    if unknown:
        raise _routes_error(f"{where} 包含未知键: {', '.join(unknown)}")
    absent = sorted(_ROUTE_REQUIRED - set(raw))
    if absent:
        raise _routes_error(f"{where} 缺少: {', '.join(absent)}")
    return BridgeRoute(
        accounts=_route_accounts(where, raw["accounts"], allowed),
        url=_route_url(where, raw["url"]),
        secret=secret_of(where, _route_secret_file(where, raw["secret_file"])),
        timeout=_route_timeout(where, raw.get("timeout", 0)),
    )


def _route_accounts(where: str, raw: object, allowed: tuple[str, ...]) -> tuple[str, ...]:
    if not isinstance(raw, list) or not raw:
        raise _routes_error(f"{where}.accounts 必须是非空的账套号列表")
    for item in raw:
        if not isinstance(item, str) or _ACCOUNT.fullmatch(item) is None:
            raise _routes_error(f"{where}.accounts 里的账套号必须是三位数字的字符串: {item!r}")
        if item not in allowed:
            raise _routes_error(f"{where}.accounts 里的账套 {item} 不在 U8CO_ACCOUNTS 里")
    if len(set(raw)) != len(raw):
        raise _routes_error(f"{where}.accounts 有重复的账套号")
    return tuple(raw)


def _route_url(where: str, raw: object) -> str:
    if not isinstance(raw, str) or not _url_ok(raw):
        raise _routes_error(f"{where}.url 必须是 http(s)://主机[:端口]/u8co")
    return raw


def _route_secret_file(where: str, raw: object) -> str:
    if not isinstance(raw, str) or not raw.strip():
        raise _routes_error(f"{where}.secret_file 必须是密钥文件路径")
    return raw.strip()


def _route_secret(where: str, path: str) -> str:
    value, problem = _read_secret(os.path.join(_env_str(RUNTIME_ROOT), path))
    if problem:
        raise _routes_error(f"{where}.secret_file {problem}")
    return value


def _route_timeout(where: str, raw: object) -> int:
    # 不写为 0，沿用 U8CO_BRIDGE_TIMEOUT；写了就与 U8CO_BRIDGE_TIMEOUT 一样不能小于 80 秒。
    if raw == 0 and not isinstance(raw, bool):
        return 0
    if not isinstance(raw, int) or isinstance(raw, bool) or raw < 80:
        raise _routes_error(f"{where}.timeout 必须是不小于 80 的整数（秒）")
    return raw


@dataclass(frozen=True)
class Settings:
    trust: tuple[TrustEntry, ...] = ()
    # 运行中重读的信任配置文件；为空时信任项固定为 trust。
    trust_file: str = ""
    # 调用方密钥文件（U8CO_KEYS_FILE）。为空时不接受调用方密钥。
    keys_file: str = ""
    enabled: bool = True
    bridge_url: str = ""
    bridge_secret: str = field(default="", repr=False)
    bridge_timeout: int = 90
    # 长时操作（存货核算记账、期末处理、经过存货核算的月末结账）读桥的超时，不小于 bridge_timeout。
    bridge_long_timeout: int = 1000
    concurrency: int = 8
    caller_concurrency: int = 4
    rpm: int = 30
    accounts: tuple[str, ...] = ()
    # 只开放读取的账套（U8CO_READONLY_ACCOUNTS，U8CO_ACCOUNTS 的子集）。写路由在访问桥和写入策略之前 403。
    read_only_accounts: tuple[str, ...] = ()
    # 只读例外（U8CO_READONLY_EXCEPTIONS）：命中的写操作穿过只读闸门，其余仍 403。
    read_only_exceptions: tuple[ReadOnlyException, ...] = ()
    timezone: str = DEFAULT_TIMEZONE
    user_header: str = DEFAULT_USER_HEADER
    audit_log: str = "stdout"
    # 审计按日文件（U8CO_AUDIT_DIR，空为不写）和 .jsonl.gz 的保留天数（U8CO_AUDIT_RETENTION_DAYS）。
    audit_dir: str = ""
    audit_retention_days: int = DEFAULT_RETENTION_DAYS
    jwt_leeway: int = 60
    # 按账套分流的桥（U8CO_BRIDGE_ROUTES_FILE）。为空时所有账套走缺省桥。
    bridge_routes: tuple[BridgeRoute, ...] = ()
    # 写入策略文件（U8CO_WRITE_POLICY_FILE，与桥 writePolicyFile 同一份 JSON）。为空时不启用。
    write_policy_file: str = ""
    # 公司间对照（U8CO_IC_MAP_FILE）。没设时为 None，公司间路由返回 404 ic_not_configured。
    ic_map: IcMap | None = None
    # 经营管理利润表行定义（U8CO_MGMT_LINES_FILE）。没设时用内置的通用一级科目定义。
    mgmt_lines: MgmtLines = DEFAULT_LINES
    # 经营管理资产负债表行定义（U8CO_MGMT_BS_LINES_FILE）。没设时用内置的通用一级科目定义。
    mgmt_bs_lines: BsLines = DEFAULT_BS_LINES
    # 调用统计（U8CO_STATS_*）。从环境变量加载时总有值（库路径为空即停用）；直接构造 Settings 不给时，健康检查不带 stats。
    stats: StatsConfig | None = None
    # 账套维护专用桥签名密钥（U8CO_ACCOUNT_OPS_SECRET_FILE，对应桥 accountOps.secretFile；未配置时返回 503，不回退 bridge_secret）。
    account_ops_secret: str = field(default="", repr=False)
    # 文档站点根地址（U8CO_DOCS_URL，以 / 结尾）。为空时 OpenAPI 的文档链接是相对站点根的地址。
    docs_url: str = ""
    # HTTPS（U8CO_TLS_*）；没配时为 None。
    tls: TlsSettings | None = None

    @property
    def configured(self) -> bool:
        if not _url_ok(self.bridge_url):
            return False
        if _HEX_SECRET.fullmatch(self.bridge_secret) is None:
            return False
        if self.bridge_long_timeout < self.bridge_timeout:
            return False
        return _limits_ok(self.bridge_timeout, self.concurrency, self.rpm, self.caller_concurrency)

    def missing(self) -> list[str]:
        """启动时提示用：列出缺的配置项名，不含任何值。"""
        found: list[str] = []
        if not _url_ok(self.bridge_url):
            found.append("U8CO_BRIDGE_URL")
        if _HEX_SECRET.fullmatch(self.bridge_secret) is None:
            found.append("U8CO_BRIDGE_SECRET_FILE")
        if not _limits_ok(self.bridge_timeout, self.concurrency, self.rpm, self.caller_concurrency):
            found.append("U8CO_BRIDGE_TIMEOUT/U8CO_RPM/U8CO_CONCURRENCY/U8CO_CALLER_CONCURRENCY")
        if self.bridge_long_timeout < self.bridge_timeout:
            found.append("U8CO_BRIDGE_LONG_TIMEOUT")
        if not self.accounts:
            found.append("U8CO_ACCOUNTS")
        if not self.trust and not self.keys_file:
            found.append("U8CO_KEYS_FILE、U8CO_TRUST_FILE 或 U8CO_OIDC_ISSUER")
        return found


def load_settings() -> Settings:
    parse_max_lines(os.environ.get("U8CO_MAX_LINES", ""))
    zone = _env_str("U8CO_TIMEZONE", DEFAULT_TIMEZONE)
    parse_zone(zone)
    # 没设 U8CO_BRIDGE_LONG_TIMEOUT 时取 1000 与 U8CO_BRIDGE_TIMEOUT 中较大的：已把普通超时调到 1000 以上的部署升级后照常可用。
    bridge_timeout = _co_int("U8CO_BRIDGE_TIMEOUT", 90)
    accounts = parse_accounts(_env_str("U8CO_ACCOUNTS"))
    read_only = parse_read_only(_env_str("U8CO_READONLY_ACCOUNTS"), accounts)
    return Settings(
        trust=load_trust(os.environ),
        trust_file=trust_path(os.environ),
        keys_file=_env_str("U8CO_KEYS_FILE"),
        enabled=_flag("U8CO_ENABLED", True),
        bridge_url=_env_str("U8CO_BRIDGE_URL"),
        bridge_secret=read_secret_file(_env_str("U8CO_BRIDGE_SECRET_FILE")),
        bridge_timeout=bridge_timeout,
        bridge_long_timeout=_co_int("U8CO_BRIDGE_LONG_TIMEOUT", max(1000, bridge_timeout)),
        concurrency=_co_int("U8CO_CONCURRENCY", 8),
        caller_concurrency=_co_int("U8CO_CALLER_CONCURRENCY", 4),
        rpm=_co_int("U8CO_RPM", 30),
        accounts=accounts,
        read_only_accounts=read_only,
        read_only_exceptions=parse_exceptions(_env_str("U8CO_READONLY_EXCEPTIONS"), read_only),
        timezone=zone,
        user_header=_user_header(_env_str("U8CO_USER_HEADER", DEFAULT_USER_HEADER)),
        audit_log=_audit_target(_env_str("U8CO_AUDIT_LOG", "stdout")),
        audit_dir=parse_audit_dir(_env_str("U8CO_AUDIT_DIR")),
        audit_retention_days=parse_retention(_env_str("U8CO_AUDIT_RETENTION_DAYS")),
        jwt_leeway=parse_leeway(_env_str("U8CO_JWT_LEEWAY", "60")),
        bridge_routes=load_bridge_routes(_env_str("U8CO_BRIDGE_ROUTES_FILE"), accounts),
        write_policy_file=_env_str("U8CO_WRITE_POLICY_FILE"),
        ic_map=_ic_map(_env_str("U8CO_IC_MAP_FILE")),
        mgmt_lines=load_mgmt_lines(_env_str("U8CO_MGMT_LINES_FILE")),
        mgmt_bs_lines=load_bs_lines(_env_str("U8CO_MGMT_BS_LINES_FILE")),
        stats=load_stats_config(os.environ),
        account_ops_secret=_account_ops_secret(_env_str("U8CO_ACCOUNT_OPS_SECRET_FILE")),
        docs_url=parse_docs_url(_env_str("U8CO_DOCS_URL")),
        tls=load_tls(os.environ),
    )


def _account_ops_secret(path: str) -> str:
    # 显式设了账套维护专用密钥文件时严格校验，读不到或权限过宽拒绝启动，避免悄悄退回普通桥密钥。
    if not path:
        return ""
    value, problem = _read_secret(path)
    if problem:
        raise SystemExit(f"U8CO_ACCOUNT_OPS_SECRET_FILE {problem}")
    return value


def _ic_map(path: str) -> IcMap | None:
    # 没设路径时不启用公司间路由；设了就严格校验，文件有问题进程起不来。
    return load_ic_map(path) if path else None
