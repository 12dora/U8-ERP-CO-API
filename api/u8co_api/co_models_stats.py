"""调用统计 /v1/co/stats/* 的查询参数和响应，以及健康检查里的统计写入状态。"""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field

_P_HELP = "耗时百分位（毫秒）：样本所在直方图档的上界；超过最后一档（30000）时给最大耗时。没有调用为 null"
_HOUR_HELP = "UTC，yyyy-MM-dd 或 yyyy-MM-ddTHH，含该日 / 该小时"

STATS_HEALTH_HELP = "本服务的调用统计写入状态（U8CO_STATS_DB）。state 为 disabled 表示没有启用"

USAGE_SUMMARY = "调用统计"
USAGE_HELP = """\
按时间范围合并调用统计的小时桶。

**用法**
- `group_by`：endpoint（缺省）、report、caller、account。按 report 分组时只统计带报表 id 的调用。
- `from`、`to` 为 UTC；缺省最近 7 天（含当天）。
- `endpoint`、`report` 按原值过滤，例如 `co:vouchers/load`。
- `items` 按调用次数从多到少。

**规则**
- 只有计数和耗时，不含过滤条件、请求体或业务数据。
- 百分位是直方图档的上界。档位（毫秒）：10、25、50、100、250、500、1000、2000、5000、10000、30000、更大。

**错误**
- 没有启用统计：404 `stats_not_configured`。
- 统计库读取失败：503 `unavailable`。

"""
CANDIDATES_SUMMARY = "通用报表转专用接口候选"
CANDIDATES_HELP = """\
列出最近一段时间里调用频繁或较慢的通用报表（`reports/uap/run`），供决定是否改做专用接口。只列出，不做任何改动。

**用法**
- `days` 时间窗，缺省 30 天。
- `min_daily_calls`：日均调用超过它入选，缺省 20。日均按整个时间窗平均。
- `min_p95_ms`：p95 超过它入选，缺省 2000。
- `reasons` 为 daily_calls、p95。

**错误**
- 没有启用统计：404 `stats_not_configured`。
- 统计库读取失败：503 `unavailable`。

"""


class StatsUsageQuery(BaseModel):
    model_config = ConfigDict(extra="forbid", populate_by_name=True)
    from_: str | None = Field(None, alias="from", max_length=13, description="起始时间。" + _HOUR_HELP)
    to: str | None = Field(None, max_length=13, description="结束时间。" + _HOUR_HELP)
    group_by: Literal["endpoint", "report", "caller", "account"] = Field("endpoint", description="分组维度")
    endpoint: str | None = Field(None, max_length=200, description="只看这个接口，如 co:vouchers/load")
    report: str | None = Field(None, max_length=200, description="只看这张通用报表（报表 id）")


class StatsCandidatesQuery(BaseModel):
    model_config = ConfigDict(extra="forbid")
    days: int = Field(30, ge=1, le=400, description="时间窗天数")
    min_daily_calls: float = Field(20, ge=0, allow_inf_nan=False, description="日均调用门槛")
    min_p95_ms: int = Field(2000, ge=0, description="p95 耗时门槛（毫秒）")


class CoStatsWriterOut(BaseModel):
    model_config = ConfigDict(extra="ignore")
    state: Literal["ok", "disabled", "degraded"] = Field(description="ok、disabled（未启用）、degraded（落库失败）")
    last_flush: str | None = Field(None, description="最近一次落库时间（UTC）")
    last_error: str | None = Field(None, description="最近一次落库失败的简短原因；恢复后清空")
    pending_keys: int = Field(0, description="内存里还没落库的汇总条数")
    dropped: int = Field(0, description="进程启动以来因内存上限丢弃的调用次数")


class CoStatsTimingOut(BaseModel):
    calls: int = Field(description="带桥耗时分解的调用次数")
    avg_login_wait_ms: float = Field(description="平均登录等待（毫秒）")
    avg_getsql_ms: float = Field(description="平均报表取数（毫秒）")
    avg_read_ms: float = Field(description="平均读取结果（毫秒）")


class CoStatsNumbers(BaseModel):
    count: int = Field(description="调用次数")
    errors_4xx: int = Field(description="4xx 次数")
    errors_5xx: int = Field(description="5xx 次数")
    p50_ms: int | None = Field(None, description=_P_HELP)
    p95_ms: int | None = Field(None, description=_P_HELP)
    p99_ms: int | None = Field(None, description=_P_HELP)
    avg_ms: float | None = Field(None, description="平均耗时（毫秒）")
    max_ms: int | None = Field(None, description="最大耗时（毫秒）")
    rows: int = Field(description="返回行数合计（报表接口）")
    bytes: int = Field(description="响应字节数合计")
    cache_hits: int = Field(description="命中结果缓存的次数")
    bridge_timing: CoStatsTimingOut | None = Field(None, description="桥返回了耗时分解时的平均值")


class CoStatsUsageItem(CoStatsNumbers):
    key: str | None = Field(None, description="分组值；没有报表、调用方或账套时为 null。一次请求涉及多个账套时为逗号分隔")


class CoStatsUsageOut(BaseModel):
    model_config = ConfigDict(populate_by_name=True)
    ok: bool = Field(description="总是 true")
    from_: str = Field(alias="from", description="实际起始小时（UTC）")
    to: str = Field(description="实际结束小时（UTC）")
    group_by: str = Field(description="分组维度")
    items: list[CoStatsUsageItem] = Field(description="各分组")
    total: CoStatsNumbers = Field(description="items 合计")
    writer: CoStatsWriterOut = Field(description="统计写入状态")


class CoStatsCandidate(CoStatsNumbers):
    report: str = Field(description="报表 id")
    daily_calls: float = Field(description="时间窗内的日均调用次数")
    reasons: list[str] = Field(description="入选原因：daily_calls、p95")


class CoStatsCandidatesOut(BaseModel):
    model_config = ConfigDict(populate_by_name=True)
    ok: bool = Field(description="总是 true")
    from_: str = Field(alias="from", description="起始小时（UTC）")
    to: str = Field(description="结束小时（UTC）")
    days: int = Field(description="时间窗天数")
    min_daily_calls: float = Field(description="日均调用门槛")
    min_p95_ms: int = Field(description="p95 门槛（毫秒）")
    items: list[CoStatsCandidate] = Field(description="入选报表，按调用次数从多到少")
    writer: CoStatsWriterOut = Field(description="统计写入状态")
