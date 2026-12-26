"""事件服务配置。JSON 文件，每一层都只收认识的键；环境变量只能改路径。

拼错的键不能悄悄落回缺省值，所以未知键一律报错并列出可用的键。
"""

from __future__ import annotations

import json
import os
import re
import urllib.parse
from collections.abc import Mapping
from dataclasses import dataclass
from datetime import tzinfo
from pathlib import Path

from co.client.u8co_client import is_http_url
from co.client.u8co_kinds import KIND_NAMES, NOTE_KINDS

from u8co_events import private_file
from u8co_events.conf_fields import ConfigError, file_path, flag, integer, known, number, section, text
from u8co_events.publish_config import (
    PublisherConf,
    PushConf,
    RedisConf,
    publisher_conf,
    push_conf,
    redis_conf,
)
from u8co_events.winhost import default_path
from u8co_events.zone import zone_of


DEFAULT_CONFIG = default_path("/etc/u8co-events/config.json", "events", "config", "config.json")
DEFAULT_STATE = default_path("/var/lib/u8co-events/state.sqlite3", "events", "data", "state.sqlite3")

_TOP_KEYS = frozenset(
    (
        "state_path",
        "bridge",
        "accounts",
        "poll_interval_seconds",
        "page_limit",
        "delete_scan_minutes",
        "backfill_events",
        "outbox_high_water",
        "redis",
        "publisher",
        "push",
        "health",
        "allow_reseed",
        "empty_scan_confirm_max",
        "auto_id_lag",
        "gl_closed_periods",
        "timezone",
    )
)
_BRIDGE_KEYS = frozenset(("base_url", "secret_file", "timeout_seconds"))
_ACCOUNT_KEYS = frozenset(("acc", "operator_file", "types", "sources", "archives", "restored_by_tests"))
_HEALTH_KEYS = frozenset(("listen",))

_ACC = re.compile(r"^\d{3}\Z")
_LISTEN = re.compile(r"^[A-Za-z0-9.:-]{1,253}:\d{1,5}\Z")

# 环境变量只覆盖路径，不覆盖行为开关。
ENV_CONFIG = "U8CO_EVENTS_CONFIG"
ENV_STATE = "U8CO_EVENTS_STATE"
ENV_SECRET = "U8CO_EVENTS_SECRET_FILE"

# 数据源。vouchers（单据，类型见 types）和 notes（应收应付票据）走单据轮询；其余各有自己的模块（见 source.py）。
SOURCE_NAMES = ("vouchers", "arap_process", "archives", "gl", "notes", "stock")
DEFAULT_SOURCES = ("vouchers",)
# 各数据源在状态与健康检查里的类型名（type_state 一行一种），不能与单据类型重名。
PROCESS_TYPES = ("ar_process", "ap_process")
GL_TYPES = ("gl_voucher",)
STOCK_TYPES = ("current_stock",)
NOTE_TYPES = NOTE_KINDS  # 与 co/client 的票据列表类型同一名单
ARCHIVE_PREFIX = "archive:"
# 有时间戳（rowversion）的档案：按水位增量读，主键扫描找删除。缺省全开。
RV_ARCHIVES = (
    "customer", "vendor", "inventory", "department", "person", "warehouse",
    "customer_class", "vendor_class", "inventory_class",
    "account", "unit", "unit_group", "settle_style", "currency", "bank", "position", "rd_style",
    "purchase_type", "sale_type", "district_class", "trade_class", "aa_bank", "user_define",
    "customer_inventory", "vendor_inventory", "exchange_rate", "reason", "customer_contact", "vendor_contact", "equipment", "pay_agreement",
    "expense_item", "batch_property",
    "shipping_choice", "pay_condition", "voucher_rd_style", "warehouse_inventory", "inventory_position",
)
# 缺省不开：要在 archives 里写明（批次档案行数随批次增长；这几类各需要自己的档案查询权限）。
OPT_IN_ARCHIVES = (
    "batch_property", "shipping_choice", "pay_condition", "voucher_rd_style", "warehouse_inventory", "inventory_position",
)
DEFAULT_ARCHIVES = tuple(name for name in RV_ARCHIVES if name not in OPT_IN_ARCHIVES)
# 按会计年度存放的档案（列表只给登录年度的行）：操作员凭证文件要写 year，见 bridge.build_lister。
PER_YEAR_ARCHIVES = ("account", "exchange_rate")
# 没有时间戳的档案：按删除扫描的节奏整表比对。缺省不开，要在 archives 里写明。
# fa_card、operator、role 数据量大或只有账套主管能读，尤其要先确认再开。
PLAIN_ARCHIVES = (
    "voucher_sign", "project", "project_category", "customer_address", "customer_invoice_company", "customer_bank", "vendor_bank",
    "fa_card", "operator", "role",
)


@dataclass(frozen=True)
class BridgeConf:
    base_url: str
    secret_file: str
    timeout_seconds: float


@dataclass(frozen=True)
class AccountConf:
    acc: str
    operator_file: str
    # 单据类型；sources 不含 vouchers 时为空。
    types: tuple[str, ...]
    sources: tuple[str, ...] = DEFAULT_SOURCES
    archives: tuple[str, ...] = DEFAULT_ARCHIVES
    # 测试账套：测试会还原它（数据库快照或备份），水位倒退是预期的，只记警告、不报不健康。
    restored_by_tests: bool = False

    def list_types(self) -> tuple[str, ...]:
        """走单据轮询（vouchers/list）的类型：单据类型，加上开了 notes 时的两种票据。"""
        notes = NOTE_TYPES if "notes" in self.sources else ()
        return self.types + notes

    def source_types(self, name: str) -> tuple[str, ...]:
        """附加数据源 name 在状态里的类型名；没开这个数据源时为空。"""
        if name not in self.sources:
            return ()
        if name == "arap_process":
            return PROCESS_TYPES
        if name == "gl":
            return GL_TYPES
        if name == "stock":
            return STOCK_TYPES
        if name == "archives":
            return tuple(ARCHIVE_PREFIX + item for item in self.archives)
        return ()

    def all_types(self) -> tuple[str, ...]:
        """这个账套在状态和健康检查里的全部类型。"""
        extra = tuple(type_ for name in self.sources for type_ in self.source_types(name))
        return self.list_types() + extra


@dataclass(frozen=True)
class HealthConf:
    listen: str


@dataclass(frozen=True)
class Config:
    state_path: str
    bridge: BridgeConf
    accounts: tuple[AccountConf, ...]
    poll_interval_seconds: float
    page_limit: int
    delete_scan_minutes: float
    backfill_events: bool
    outbox_high_water: int
    redis: RedisConf
    publisher: PublisherConf
    health: HealthConf
    # 状态库是新的、但 Redis 里该账套的流已经存在时（多半是状态卷丢了），缺省拒绝启动。
    # 确认要从现在起重新回填（丢掉上次水位之后、以及发件箱里没发出的变化）才设 true。
    allow_reseed: bool = False
    # 主键扫描一张都没扫到、快照里却有单据时，逐张 vouchers/load 确认的上限；0 表示不确认，照旧报错。
    empty_scan_confirm_max: int = 50
    # 应收应付处理按自增号（Auto_ID）取增量时，每轮回看的最少条数：未提交的事务占了号、晚于后面的号提交时不漏。
    auto_id_lag: int = 500
    # 总账凭证摘要除未结账月份外，再看最近几个已结账月份（结账前一刻的改动）。
    gl_closed_periods: int = 1
    # 登录日期和缺省年度按哪个时区取今天；None 为本机时区。
    timezone: tzinfo | None = None
    # 只在 publisher.kind=http 时有值。
    push: PushConf | None = None

    def codes(self) -> frozenset[str]:
        """配置里的账套号。发布和积压只看这些账套的事件。"""
        return frozenset(account.acc for account in self.accounts)

    def pairs(self) -> frozenset[tuple[str, str]]:
        """配置里的全部（账套, 类型）。状态和健康检查只看这些，去掉的类型留下的旧行不算。"""
        return frozenset((account.acc, type_) for account in self.accounts for type_ in account.all_types())


def _base_url_ok(value: str) -> bool:
    """http(s)://主机[:端口]/u8co，主机可以是 IPv6 字面量；不带账号口令、查询和锚点。"""
    # urlsplit 会悄悄丢掉换行和制表符，空白与控制字符要先挡掉。
    if any(char <= " " or char in "?#" for char in value):
        return False
    try:
        parts = urllib.parse.urlsplit(value.rstrip("/"))
        port = parts.port
    except ValueError:
        return False
    if not is_http_url(parts) or "@" in parts.netloc:
        return False
    return parts.path == "/u8co" and port != 0


def _bridge(data: Mapping, env: Mapping[str, str]) -> BridgeConf:
    sec = section(data, "bridge", _BRIDGE_KEYS)
    base_url = text(sec, "base_url", "", "bridge.base_url")
    if not _base_url_ok(base_url):
        raise ConfigError("配置项 bridge.base_url 必须形如 http(s)://主机[:端口]/u8co")
    secret = env.get(ENV_SECRET, "").strip() or text(sec, "secret_file", "", "bridge.secret_file")
    return BridgeConf(
        base_url=base_url.rstrip("/"),
        secret_file=file_path(secret, "bridge.secret_file"),
        timeout_seconds=number(sec, "timeout_seconds", 60, (5, 600), "bridge.timeout_seconds"),
    )


def _types(value: object, where: str) -> tuple[str, ...]:
    if value is None:
        return KIND_NAMES
    if not isinstance(value, list) or not value:
        raise ConfigError(f"配置项 {where} 必须是非空数组，或者不写（表示全部类型）")
    seen: list[str] = []
    for item in value:
        if item not in KIND_NAMES:
            raise ConfigError(f"配置项 {where} 里有未知的单据类型 {item!r}")
        if item in seen:
            raise ConfigError(f"配置项 {where} 里 {item} 重复")
        seen.append(item)
    return tuple(seen)


def _names(value: object, allowed: tuple[str, ...], what: str, where: str) -> tuple[str, ...]:
    """非空、不重复、都在 allowed 里的名字数组。"""
    if not isinstance(value, list) or not value:
        raise ConfigError(f"配置项 {where} 必须是非空数组，或者不写（表示缺省）")
    seen: list[str] = []
    for item in value:
        if item not in allowed:
            raise ConfigError(f"配置项 {where} 里有未知的{what} {item!r}；可用的：{', '.join(allowed)}")
        if item in seen:
            raise ConfigError(f"配置项 {where} 里 {item} 重复")
        seen.append(item)
    return tuple(seen)


def _sources(item: Mapping, where: str) -> tuple[tuple[str, ...], tuple[str, ...], tuple[str, ...]]:
    """（sources, types, archives）。types 只在开了 vouchers 时有效，archives 只在开了 archives 时有效。"""
    raw = item.get("sources")
    sources = DEFAULT_SOURCES if raw is None else _names(raw, SOURCE_NAMES, "数据源", where + ".sources")
    if "vouchers" in sources:
        types = _types(item.get("types"), where + ".types")
    elif item.get("types") is not None:
        raise ConfigError(f"配置项 {where}.types 只在 sources 含 vouchers 时有效")
    else:
        types = ()
    raw_archives = item.get("archives")
    if raw_archives is None:
        archives = DEFAULT_ARCHIVES
    elif "archives" not in sources:
        raise ConfigError(f"配置项 {where}.archives 只在 sources 含 archives 时有效")
    else:
        archives = _names(raw_archives, RV_ARCHIVES + PLAIN_ARCHIVES, "档案", where + ".archives")
    return sources, types, archives


def _account(item: object, index: int) -> AccountConf:
    where = f"accounts[{index}]"
    if not isinstance(item, dict):
        raise ConfigError(f"配置项 {where} 必须是对象")
    known(item, _ACCOUNT_KEYS, "配置项 " + where)
    acc = text(item, "acc", "", where + ".acc")
    if _ACC.fullmatch(acc) is None:
        raise ConfigError(f"配置项 {where}.acc 必须是 3 位数字账套号")
    operator = file_path(text(item, "operator_file", "", where + ".operator_file"), where + ".operator_file")
    sources, types, archives = _sources(item, where)
    restored = flag(item, "restored_by_tests", False, where + ".restored_by_tests")
    return AccountConf(
        acc=acc, operator_file=operator, types=types, sources=sources, archives=archives, restored_by_tests=restored
    )


def _accounts(data: Mapping) -> tuple[AccountConf, ...]:
    value = data.get("accounts")
    if not isinstance(value, list) or not value:
        raise ConfigError("配置项 accounts 必须是非空数组")
    accounts = tuple(_account(item, index) for index, item in enumerate(value))
    codes = [account.acc for account in accounts]
    if len(set(codes)) != len(codes):
        raise ConfigError("配置项 accounts 里账套号重复")
    return accounts


def _health(data: Mapping) -> HealthConf:
    sec = section(data, "health", _HEALTH_KEYS)
    listen = text(sec, "listen", "127.0.0.1:8090", "health.listen")
    if listen and _LISTEN.fullmatch(listen) is None:
        raise ConfigError("配置项 health.listen 必须形如 127.0.0.1:8090，或者留空表示不开")
    return HealthConf(listen=listen)


def _timezone(data: Mapping) -> tzinfo | None:
    if data.get("timezone") is None:
        return None
    try:
        return zone_of(text(data, "timezone", "", "timezone"))
    except ValueError as exc:
        raise ConfigError(f"配置项 timezone {exc}") from None


def from_dict(data: object, env: Mapping[str, str] | None = None) -> Config:
    if not isinstance(data, dict):
        raise ConfigError("配置文件必须是 JSON 对象")
    known(data, _TOP_KEYS, "配置文件")
    env = os.environ if env is None else env
    state = env.get(ENV_STATE, "").strip() or text(data, "state_path", DEFAULT_STATE, "state_path")
    publisher = publisher_conf(data)
    return Config(
        state_path=file_path(state, "state_path"),
        bridge=_bridge(data, env),
        accounts=_accounts(data),
        poll_interval_seconds=number(data, "poll_interval_seconds", 30, (5, 3600), "poll_interval_seconds"),
        page_limit=integer(data, "page_limit", 500, (1, 500), "page_limit"),
        delete_scan_minutes=number(data, "delete_scan_minutes", 30, (0, 10080), "delete_scan_minutes"),
        backfill_events=flag(data, "backfill_events", False, "backfill_events"),
        outbox_high_water=integer(data, "outbox_high_water", 100_000, (1000, 10_000_000), "outbox_high_water"),
        redis=redis_conf(data, env),
        publisher=publisher,
        push=push_conf(data, publisher.kind),
        health=_health(data),
        allow_reseed=flag(data, "allow_reseed", False, "allow_reseed"),
        empty_scan_confirm_max=integer(data, "empty_scan_confirm_max", 50, (0, 500), "empty_scan_confirm_max"),
        auto_id_lag=integer(data, "auto_id_lag", 500, (50, 1_000_000), "auto_id_lag"),
        gl_closed_periods=integer(data, "gl_closed_periods", 1, (0, 12), "gl_closed_periods"),
        timezone=_timezone(data),
    )


def config_path() -> Path:
    return Path(os.environ.get(ENV_CONFIG, "").strip() or DEFAULT_CONFIG)


def load(path: Path | None = None) -> Config:
    target = path if path is not None else config_path()
    try:
        # Windows 上的记事本保存时可能带 BOM。
        raw = target.read_text(encoding="utf-8-sig")
    except OSError:
        raise ConfigError(f"无法读取配置文件 {target}") from None
    except UnicodeDecodeError:
        raise ConfigError(f"配置文件 {target} 不是 UTF-8 文本") from None
    try:
        data = json.loads(raw)
    except json.JSONDecodeError as exc:
        raise ConfigError(f"配置文件 {target} 不是合法 JSON：第 {exc.lineno} 行") from None
    return from_dict(data)


def read_private(path: str, what: str) -> str:
    """读只给运行账户的小文件（密钥、凭证）。别的账户有任何权限都拒绝（private_file）。"""
    target = Path(path).expanduser()
    try:
        with open(target, "rb") as handle:
            if private_file.exposed(handle.fileno()):
                raise ConfigError(f"{what}文件 {target} 权限过宽，请 chmod 600（Windows 上收紧 ACL）")
            return handle.read().decode("utf-8-sig")
    except FileNotFoundError:
        raise ConfigError(f"未找到{what}文件 {target}") from None
    except (OSError, UnicodeDecodeError):
        raise ConfigError(f"无法读取{what}文件 {target}") from None


def read_secret(path: str) -> str:
    return read_private(path, "密钥").strip()
