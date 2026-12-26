"""调用统计的 SQLite 存储（WAL，synchronous=NORMAL）。每次操作开一个连接，用完即关。

表 usage_hourly：一行是一个小时内同一 (endpoint, report, caller, account) 的汇总；只存计数和耗时。
主键以 hour_utc 开头，按时间范围查询和清理都走主键。
"""

from __future__ import annotations

import sqlite3
from collections.abc import Mapping
from contextlib import closing
from pathlib import Path
from typing import get_args

from u8co_api.co_models_stats import StatsGroup
from u8co_api.co_stats_bucket import HIST_COLUMNS, KEY_COLUMNS, SUM_COLUMNS, Bucket

TABLE = "usage_hourly"
GROUPS = get_args(StatsGroup)
# 等另一个写事务的最长时间（秒）。只在后台落库线程和统计查询里等，不占业务请求。
BUSY_SECONDS = 5.0
_VALUE_COLUMNS = SUM_COLUMNS + ("max_ms",) + HIST_COLUMNS
_ALL_COLUMNS = KEY_COLUMNS + _VALUE_COLUMNS

_CREATE = (
    f"CREATE TABLE IF NOT EXISTS {TABLE} ("
    + ", ".join(f"{name} TEXT NOT NULL" for name in KEY_COLUMNS)
    + ", "
    + ", ".join(f"{name} INTEGER NOT NULL DEFAULT 0" for name in _VALUE_COLUMNS)
    + f", PRIMARY KEY ({', '.join(KEY_COLUMNS)})) WITHOUT ROWID"
)
_UPSERT = (
    f"INSERT INTO {TABLE} ({', '.join(_ALL_COLUMNS)}) VALUES ({', '.join('?' * len(_ALL_COLUMNS))}) "
    f"ON CONFLICT ({', '.join(KEY_COLUMNS)}) DO UPDATE SET "
    + ", ".join(f"{name} = {name} + excluded.{name}" for name in SUM_COLUMNS + HIST_COLUMNS)
    + ", max_ms = max(max_ms, excluded.max_ms)"
)
_AGGREGATES = ", ".join(
    [f"SUM({name})" for name in SUM_COLUMNS] + ["MAX(max_ms)"] + [f"SUM({name})" for name in HIST_COLUMNS]
)

Key = tuple[str, str, str, str, str]


class StatsStore:
    def __init__(self, path: str) -> None:
        self.path = path

    def _connect(self) -> sqlite3.Connection:
        conn = sqlite3.connect(self.path, timeout=BUSY_SECONDS)
        try:
            conn.execute("PRAGMA journal_mode=WAL")
            conn.execute("PRAGMA synchronous=NORMAL")
            conn.execute(_CREATE)
        except BaseException:
            conn.close()
            raise
        return conn

    def _connect_readonly(self) -> sqlite3.Connection:
        # 查询用只读连接：不切日志模式、不建表，库写不进去时已有数据照样能查；库不存在时报错，不新建。
        uri = Path(self.path).absolute().as_uri() + "?mode=ro"
        return sqlite3.connect(uri, uri=True, timeout=BUSY_SECONDS)

    def write(self, batch: Mapping[Key, Bucket]) -> None:
        """一个事务里按键累加。空批次也写一次库版本号，用来确认库仍然可写。"""
        with closing(self._connect()) as conn, conn:
            conn.execute("PRAGMA user_version = 1")
            conn.executemany(_UPSERT, [key + _values(bucket) for key, bucket in batch.items()])

    def prune(self, before_hour: str) -> int:
        """删掉 hour_utc 早于 before_hour 的行，返回删除的行数。"""
        with closing(self._connect()) as conn, conn:
            return conn.execute(f"DELETE FROM {TABLE} WHERE hour_utc < ?", (before_hour,)).rowcount

    def aggregate(self, group: str, hours: tuple[str, str], only: Mapping[str, str]) -> list[tuple[str, Bucket]]:
        """hours 含首尾两个小时内按 group 合并；only 是按列相等的过滤。按调用次数从多到少。
        按 report 分组时只算带报表 id 的行。列名只取自 GROUPS，值全部走参数。"""
        if group not in GROUPS or not set(only) <= set(GROUPS):
            raise ValueError("unknown column")
        where = ["hour_utc >= ?", "hour_utc <= ?"] + [f"{name} = ?" for name in only]
        if group == "report":
            where.append("report <> ''")
        sql = (
            f"SELECT {group}, {_AGGREGATES} FROM {TABLE} WHERE {' AND '.join(where)} "
            f"GROUP BY {group} ORDER BY SUM(count) DESC, {group}"
        )
        with closing(self._connect_readonly()) as conn:
            found = conn.execute(sql, (*hours, *only.values())).fetchall()
        return [(row[0], _bucket(row[1:])) for row in found]

    def detail(self, hours: tuple[str, str]) -> list[tuple[str, str, str, str, Bucket]]:
        """hours 含首尾内按（调用方, 接口, 账套）合并：(caller, endpoint, account, 最后有调用的小时, 桶)。"""
        sql = (
            f"SELECT caller, endpoint, account, MAX(hour_utc), {_AGGREGATES} FROM {TABLE} "
            "WHERE hour_utc >= ? AND hour_utc <= ? GROUP BY caller, endpoint, account"
        )
        with closing(self._connect_readonly()) as conn:
            found = conn.execute(sql, hours).fetchall()
        return [(*row[:4], _bucket(row[4:])) for row in found]

    def last_hours(self) -> dict[str, str]:
        """保留期内每个调用方最后有调用的小时。"""
        with closing(self._connect_readonly()) as conn:
            return dict(conn.execute(f"SELECT caller, MAX(hour_utc) FROM {TABLE} GROUP BY caller").fetchall())


def _values(bucket: Bucket) -> tuple[int, ...]:
    return (*(getattr(bucket, name) for name in SUM_COLUMNS), bucket.max_ms, *bucket.hist)


def _bucket(row: tuple) -> Bucket:
    sums = len(SUM_COLUMNS)
    named = dict(zip(SUM_COLUMNS, row[:sums], strict=True))
    return Bucket(**named, max_ms=row[sums], hist=list(row[sums + 1 :]))
