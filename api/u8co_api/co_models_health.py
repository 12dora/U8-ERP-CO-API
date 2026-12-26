"""/v1/co/health 的出参：缺省桥的状态与许可点数，以及按账套分流的各路由桥（U8CO_BRIDGE_ROUTES_FILE）。"""

from __future__ import annotations

import re

from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    StrictBool,
    StrictInt,
    StrictStr,
    ValidationError,
    field_validator,
    model_serializer,
)

from u8co_api.co_models_license import PACKS_HELP, SOURCE_HELP, CoLicensePack, license_packs, license_source
from u8co_api.co_models_stats import STATS_HEALTH_HELP, CoStatsWriterOut

_OUT = ConfigDict(extra="ignore")
_LICENSE_STATES = frozenset(("ok", "near", "full", "unknown"))
_LICENSE_SUB = re.compile(r"^[A-Z]{2}\Z")
_LICENSE_KEYS = ("used", "limit", "full_24h")

ROUTES_HELP = (
    "按账套分流的桥（U8CO_BRIDGE_ROUTES_FILE），按文件中的顺序各一项。未配置分流时省略。"
    "顶层的 ok、version、license* 只描述缺省桥"
)


def _license_counts(value: object) -> dict[str, int] | None:
    # 只留 used、limit、full_24h 里的非负整数，别的键和值都丢掉；一个都不剩就整项丢掉。
    if not isinstance(value, dict):
        return None
    counts = {key: value[key] for key in _LICENSE_KEYS if _count(value.get(key))}
    return counts or None


def _count(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool) and value >= 0


def license_detail(value: object) -> dict[str, dict[str, int]] | None:
    """桥报告的各子系统许可点数。键只收两位大写字母的子系统码，其余一律丢掉。"""
    if not isinstance(value, dict):
        return None
    kept: dict[str, dict[str, int]] = {}
    for sub, raw in value.items():
        counts = _license_counts(raw)
        if isinstance(sub, str) and _LICENSE_SUB.fullmatch(sub) and counts is not None:
            kept[sub] = counts
    return kept or None


_COMPAT_STATES = frozenset(("pending", "ok", "drift", "no_baseline", "unknown"))
COMPAT_HELP = "缺省桥的兼容性自检摘要：pending、ok、drift、no_baseline 或 unknown，细节用 compat/status。旧版桥不报则省略"
COMPAT_CHANGES_HELP = "缺省桥自检发现的差异条数（与基线不同的条目总数）。旧版桥不报则省略"
COMPAT_AT_HELP = "缺省桥最近一次服务器侧探测完成的时间（UTC，ISO 8601）。尚无记录或旧版桥未上报时省略"
_POLICY_STATES = frozenset(("off", "ok", "invalid", "missing", "unknown"))
WRITE_POLICY_HELP = (
    "缺省桥的写入策略（桥 config.json 的 writePolicyFile）：state 为 off（未配置）、ok、invalid（新内容无效，仍按上一份"
    "有效策略）、missing（文件不存在，写入全部拒绝）。旧版桥不报则省略"
)
API_POLICY_HELP = "本服务的写入策略（U8CO_WRITE_POLICY_FILE），形状同 write_policy。未配置时省略"

BRIDGE_HELP = (
    "与缺省桥的连接状态，取值同 /healthz：ok，或 refused（桥可达但拒绝本服务的请求：来源地址、连接密钥或时间不符，"
    "此时其他接口都会失败）。旧版桥不报告签名检查的结论，按 ok"
)
API_KEYS_HELP = "调用方密钥文件（U8CO_KEYS_FILE）：ok，或 degraded（文件的新内容无效，仍用上一份）。未配置时省略"


READ_ONLY_HELP = "缺省桥的只读账套（桥 config.json 的 readOnlyAccounts），这些账套的写路由一律 403。未配置或旧版桥未上报时省略"
READ_ONLY_EXC_HELP = "缺省桥的只读例外（readOnlyExceptions）的非机密摘要：账套、操作员或调用系统，以及 open（操作编号）或原有写法的 type、op。未配置或旧版桥未上报时省略"
SIMULATED_HELP = "缺省桥是模拟桥（开发用，数据是假的，不连 U8）时为 true。真实桥省略"
REPLICATED_HELP = "桥的第二级写入总开关（enableReplicatedWrites，缺省 false）；关闭时结账、核算、期初等写入 403。旧版桥不报则省略"
WEDGED_HELP = "缺省桥「登录状态不是 0」的自愈情况：active、count_24h、last_at、recycles_24h、restarts_24h。旧版桥不报则省略"
API_READ_ONLY_HELP = "本服务的只读账套（U8CO_READONLY_ACCOUNTS），这些账套的写路由在访问桥之前 403 account_read_only。未配置时省略"
API_READ_ONLY_EXC_HELP = "本服务的只读例外（U8CO_READONLY_EXCEPTIONS）的非机密摘要，字段同 read_only_exceptions。未配置时省略"
_ACC = re.compile(r"^[0-9]{3}\Z")


def read_only_of(value: object) -> list[str] | None:
    """只读账套列表：只留三位数字的账套号；不是列表或一个不剩时整项省略。"""
    if not isinstance(value, list):
        return None
    kept = [item for item in value if isinstance(item, str) and _ACC.fullmatch(item)]
    return kept or None


def compat_of(value: object) -> str | None:
    """桥报告的兼容性自检摘要：只收已知的五个值。"""
    return value if isinstance(value, str) and value in _COMPAT_STATES else None


def compat_changes_of(value: object) -> int | None:
    return value if _count(value) else None


def compat_at_of(value: object) -> str | None:
    return value if isinstance(value, str) and 0 < len(value) <= 40 else None


def replicated_of(value: object) -> bool | None:
    """桥报告的第二级写入总开关：只收布尔值，别的一律省略。"""
    return value if isinstance(value, bool) else None


class CoWritePolicyFreeze(BaseModel):
    model_config = ConfigDict(extra="ignore", populate_by_name=True)
    global_: bool = Field(False, alias="global", description="是否冻结全部账套")
    accounts: list[str] = Field(default_factory=list, description="冻结的账套号")


class CoSameMonthRule(BaseModel):
    model_config = _OUT
    acc: StrictStr = Field(description="\"*\" 或账套号")
    type: StrictStr = Field(description="单据类型")
    op: StrictStr = Field(description="\"*\" 或操作")
    mode: StrictStr = Field(description="off、warn、block")


class CoSameMonthHealth(BaseModel):
    model_config = _OUT
    hash: StrictStr = Field(description="sameMonth 段解析结果的规范 JSON（键排序、无空白）的 SHA-256 十六进制，桥与本服务相同")
    rules: list[CoSameMonthRule] = Field(description="规则行，按文件里的顺序（不含 comment）")


class CoWritePolicyHealth(BaseModel):
    model_config = _OUT
    state: str = Field(description="off、ok、invalid、missing；无法读取时为 unknown")
    version: int | None = Field(None, description="当前有效策略的 version；没有有效策略时为 null")
    loaded_at: str | None = Field(None, description="当前有效策略的加载时间（UTC，ISO 8601）")
    freeze: CoWritePolicyFreeze | None = Field(None, description="冻结情况")
    window_open: bool | None = Field(None, description="此刻是否在允许写入的时段内（含 denyDates）")
    same_month: CoSameMonthHealth | None = Field(None, description="sameMonth 段（跨月检查）；策略里没有这一段时省略")

    @field_validator("same_month", mode="before")
    @classmethod
    def _same_month(cls, value: object) -> CoSameMonthHealth | None:
        # 形状不对只丢这一项，write_policy 其余字段照常给出。
        try:
            return None if value is None else CoSameMonthHealth.model_validate(value)
        except ValidationError:
            return None

    @field_validator("state")
    @classmethod
    def _state(cls, value: str) -> str:
        if value not in _POLICY_STATES:
            raise ValueError("unknown state")
        return value


def write_policy_of(value: object) -> CoWritePolicyHealth | None:
    """桥或本服务报告的写入策略对象；形状不对时整项丢掉（健康检查不因此失败）。"""
    if not isinstance(value, dict):
        return None
    try:
        return CoWritePolicyHealth.model_validate(value)
    except ValidationError:
        return None


class CoWedgedLogins(BaseModel):
    model_config = _OUT
    active: StrictBool = Field(description="有操作员此刻判为卡住")
    count_24h: StrictInt = Field(ge=0, description="近 24 小时判为卡住的次数")
    last_at: StrictStr | None = Field(None, description="最近一次卡住的时间（UTC，ISO 8601）；没有为 null")
    recycles_24h: StrictInt = Field(ge=0, description="近 24 小时换写线程次数")
    restarts_24h: StrictInt = Field(ge=0, description="近 24 小时因此请求重启进程的次数")

    @model_serializer(mode="wrap")
    def _keep_last_at(self, nxt):
        # 桥在没有最近一次时仍给 last_at: null；exclude_none 会把 null 丢掉，这里补回去。
        data = nxt(self)
        data["last_at"] = self.last_at
        return data


def simulated_of(value: object) -> bool | None:
    return True if value is True else None


def wedged_logins_of(value: object) -> CoWedgedLogins | None:
    """桥报告的「登录状态不是 0」自愈对象；形状不对时整项丢掉（健康检查不因此失败）。"""
    if not isinstance(value, dict):
        return None
    try:
        return CoWedgedLogins.model_validate(value)
    except ValidationError:
        return None


class CoRouteHealth(BaseModel):
    model_config = _OUT
    route: str = Field(description="路由名：routes[序号]，序号从 0 起，与审计行的 bridge 字段一致")
    accounts: list[str] = Field(description="这个桥服务的账套号")
    ok: bool = Field(description="这个桥是否可用")
    version: str | None = Field(None, description="桥报告的版本；不可用时省略")
    simulated: bool | None = Field(None, description="这个桥是模拟桥时为 true，含义同顶层 simulated")
    error: str | None = Field(None, description="不可用时的错误码；可用时省略")
    bridge: str | None = Field(None, description="与这个桥的连接状态：ok、refused、unhealthy 或 unreachable，含义同 /healthz")
    write_policy: CoWritePolicyHealth | None = Field(None, description="这个桥的写入策略，形状同顶层 write_policy")
    replicated_writes: bool | None = Field(None, description="这个桥的第二级写入总开关，含义同顶层 replicated_writes")
    wedged_logins: CoWedgedLogins | None = Field(None, description="这个桥的「登录状态不是 0」自愈，形状同顶层 wedged_logins")
    compat: str | None = Field(None, description="这个桥的兼容性自检摘要，含义同顶层 compat")
    compat_changes: int | None = Field(None, description="这个桥自检发现的差异条数，含义同顶层 compat_changes")
    compat_checked_at: str | None = Field(None, description="这个桥最近一次服务器侧探测的时间，含义同顶层 compat_checked_at")

    @field_validator("simulated", mode="before")
    @classmethod
    def _simulated(cls, value: object) -> bool | None:
        return simulated_of(value)

    @field_validator("replicated_writes", mode="before")
    @classmethod
    def _replicated(cls, value: object) -> bool | None:
        return replicated_of(value)

    @field_validator("write_policy", mode="before")
    @classmethod
    def _write_policy(cls, value: object) -> CoWritePolicyHealth | None:
        return write_policy_of(value)

    @field_validator("wedged_logins", mode="before")
    @classmethod
    def _wedged_logins(cls, value: object) -> CoWedgedLogins | None:
        return wedged_logins_of(value)

    @field_validator("compat", mode="before")
    @classmethod
    def _compat(cls, value: object) -> str | None:
        return compat_of(value)

    @field_validator("compat_changes", mode="before")
    @classmethod
    def _compat_changes(cls, value: object) -> int | None:
        return compat_changes_of(value)

    @field_validator("compat_checked_at", mode="before")
    @classmethod
    def _compat_at(cls, value: object) -> str | None:
        return compat_at_of(value)


class CoHealthOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="桥是否可用")
    version: str = Field(description="桥报告的版本")
    bridge: str | None = Field(None, description=BRIDGE_HELP)
    simulated: bool | None = Field(None, description=SIMULATED_HELP)
    license: str | None = Field(
        None,
        description="U8 许可点数：ok、near（将满）、full（已满）、unknown（无法读取）。旧版桥未上报时省略",
    )
    license_detail: dict[str, dict[str, int]] | None = Field(
        None,
        description="按子系统（SA、GL 等两位码）的许可点数：used 已用、limit 总数、full_24h 近 24 小时已满次数。没有则省略",
    )

    license_source: str | None = Field(None, description=SOURCE_HELP)
    license_packs: dict[str, CoLicensePack] | None = Field(None, description=PACKS_HELP)
    routes: list[CoRouteHealth] | None = Field(None, description=ROUTES_HELP)
    write_policy: CoWritePolicyHealth | None = Field(None, description=WRITE_POLICY_HELP)
    api_write_policy: CoWritePolicyHealth | None = Field(None, description=API_POLICY_HELP)
    read_only_accounts: list[str] | None = Field(None, description=READ_ONLY_HELP)
    read_only_exceptions: list[dict] | None = Field(None, description=READ_ONLY_EXC_HELP)
    api_caller_keys: str | None = Field(None, description=API_KEYS_HELP)
    api_read_only_accounts: list[str] | None = Field(None, description=API_READ_ONLY_HELP)
    api_read_only_exceptions: list[dict] | None = Field(None, description=API_READ_ONLY_EXC_HELP)
    replicated_writes: bool | None = Field(None, description=REPLICATED_HELP)
    wedged_logins: CoWedgedLogins | None = Field(None, description=WEDGED_HELP)
    compat: str | None = Field(None, description=COMPAT_HELP)
    compat_changes: int | None = Field(None, description=COMPAT_CHANGES_HELP)
    compat_checked_at: str | None = Field(None, description=COMPAT_AT_HELP)
    stats: CoStatsWriterOut | None = Field(None, description=STATS_HEALTH_HELP)

    @field_validator("compat", mode="before")
    @classmethod
    def _compat(cls, value: object) -> str | None:
        return compat_of(value)

    @field_validator("compat_changes", mode="before")
    @classmethod
    def _compat_changes(cls, value: object) -> int | None:
        return compat_changes_of(value)

    @field_validator("compat_checked_at", mode="before")
    @classmethod
    def _compat_at(cls, value: object) -> str | None:
        return compat_at_of(value)

    @field_validator("simulated", mode="before")
    @classmethod
    def _simulated(cls, value: object) -> bool | None:
        return simulated_of(value)

    @field_validator("replicated_writes", mode="before")
    @classmethod
    def _replicated(cls, value: object) -> bool | None:
        return replicated_of(value)

    @field_validator("write_policy", "api_write_policy", mode="before")
    @classmethod
    def _write_policy(cls, value: object) -> CoWritePolicyHealth | None:
        return write_policy_of(value)

    @field_validator("read_only_accounts", "api_read_only_accounts", mode="before")
    @classmethod
    def _read_only(cls, value: object) -> list[str] | None:
        return read_only_of(value)

    @field_validator("read_only_exceptions", "api_read_only_exceptions", mode="before")
    @classmethod
    def _exceptions(cls, value: object) -> list[dict] | None:
        if not isinstance(value, list):
            return None
        kept = [item for item in value if isinstance(item, dict)]
        return kept or None

    @field_validator("license", mode="before")
    @classmethod
    def _license(cls, value: object) -> str | None:
        return value if isinstance(value, str) and value in _LICENSE_STATES else None

    @field_validator("license_detail", mode="before")
    @classmethod
    def _license_detail(cls, value: object) -> dict[str, dict[str, int]] | None:
        return license_detail(value)

    @field_validator("license_source", mode="before")
    @classmethod
    def _license_source(cls, value: object) -> str | None:
        return license_source(value)

    @field_validator("license_packs", mode="before")
    @classmethod
    def _license_packs(cls, value: object) -> dict[str, dict] | None:
        return license_packs(value)

    @field_validator("wedged_logins", mode="before")
    @classmethod
    def _wedged_logins(cls, value: object) -> CoWedgedLogins | None:
        return wedged_logins_of(value)
