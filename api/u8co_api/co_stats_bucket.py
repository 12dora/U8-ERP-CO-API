"""调用统计的数据结构：一次请求的样本、按小时汇总的桶、耗时直方图和百分位。

耗时直方图的档位固定（毫秒上界 BOUNDS，外加超出最后一档的一格）。百分位取样本所在档的上界，
落在最后一格时取该桶的最大耗时。档位一旦入库就不能改：改了要换列名并迁移。
"""

from __future__ import annotations

from bisect import bisect_left
from dataclasses import dataclass, field

BOUNDS = (10, 25, 50, 100, 250, 500, 1000, 2000, 5000, 10000, 30000)
HIST_COLUMNS = tuple(f"lat_{bound}" for bound in BOUNDS) + ("lat_over",)
# 桶的键。report、caller、account 没有时为空串（SQLite 主键里的 NULL 互不相等，会插出重复行）。
KEY_COLUMNS = ("hour_utc", "endpoint", "report", "caller", "account")
# 相加合并的列；列名与 Bucket 的属性名相同。max_ms 取较大值，直方图逐格相加。
SUM_COLUMNS = (
    "count",
    "err_4xx",
    "err_5xx",
    "sum_ms",
    "rows_sum",
    "bytes_sum",
    "cache_hits",
    "timed",
    "bridge_login_wait_ms_sum",
    "bridge_getsql_ms_sum",
    "bridge_read_ms_sum",
)


@dataclass(frozen=True)
class Sample:
    """一次请求要计入统计的部分。只有计数和耗时，没有过滤条件、请求体或业务数据。"""

    endpoint: str
    status: int
    took_ms: int
    caller: str = ""
    account: str = ""
    report: str = ""
    rows: int = 0
    size: int = 0
    cache_hit: bool = False
    # 桥返回的 (login_wait_ms, getsql_ms, read_ms)；桥没给时为 None。
    timing: tuple[int, int, int] | None = None


@dataclass
class Bucket:
    count: int = 0
    err_4xx: int = 0
    err_5xx: int = 0
    sum_ms: int = 0
    rows_sum: int = 0
    bytes_sum: int = 0
    cache_hits: int = 0
    # 带桥耗时分解的请求数，三个分解合计按它求平均。
    timed: int = 0
    bridge_login_wait_ms_sum: int = 0
    bridge_getsql_ms_sum: int = 0
    bridge_read_ms_sum: int = 0
    max_ms: int = 0
    hist: list[int] = field(default_factory=lambda: [0] * len(HIST_COLUMNS))

    def add(self, sample: Sample) -> None:
        self.count += 1
        self.err_4xx += 400 <= sample.status < 500
        self.err_5xx += sample.status >= 500
        self.sum_ms += sample.took_ms
        self.max_ms = max(self.max_ms, sample.took_ms)
        self.rows_sum += sample.rows
        self.bytes_sum += sample.size
        self.cache_hits += sample.cache_hit
        self.hist[slot_of(sample.took_ms)] += 1
        if sample.timing is not None:
            self.timed += 1
            self.bridge_login_wait_ms_sum += sample.timing[0]
            self.bridge_getsql_ms_sum += sample.timing[1]
            self.bridge_read_ms_sum += sample.timing[2]

    def merge(self, other: Bucket) -> None:
        for name in SUM_COLUMNS:
            setattr(self, name, getattr(self, name) + getattr(other, name))
        self.max_ms = max(self.max_ms, other.max_ms)
        self.hist = [mine + theirs for mine, theirs in zip(self.hist, other.hist, strict=True)]


def slot_of(took_ms: int) -> int:
    """耗时落在第几格：不超过某档上界的归入该档，超过最后一档的归入最后一格。"""
    return bisect_left(BOUNDS, took_ms)


def percentile(bucket: Bucket, percent: int) -> int | None:
    """第 percent 百分位所在档的上界（毫秒）；最后一格给最大耗时；没有样本为 None。"""
    total = sum(bucket.hist)
    if total <= 0:
        return None
    # 向上取整的名次，全用整数算。
    rank = max(1, (percent * total + 99) // 100)
    seen = 0
    for index, count in enumerate(bucket.hist):
        seen += count
        if seen >= rank:
            return BOUNDS[index] if index < len(BOUNDS) else bucket.max_ms
    return bucket.max_ms
