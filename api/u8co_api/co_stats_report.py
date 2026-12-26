"""调用统计的本机报告（u8co-api stats、keys list）：只读统计库，按调用方和按接口汇总。"""

from __future__ import annotations

import os
import re
import sqlite3
from collections import Counter
from collections.abc import Mapping
from dataclasses import dataclass, field
from datetime import datetime, timedelta

from u8co_api.caller_keys_file import KeyFileError
from u8co_api.co_stats_bucket import Bucket, percentile
from u8co_api.co_stats_config import load_stats_config
from u8co_api.co_stats_query import hour_of
from u8co_api.co_stats_store import StatsStore

KEY, OIDC, OTHER = "key", "oidc", "other"
TOP_OPERATIONS = 5
ENABLE_HINT = "调用统计未启用：设置 U8CO_STATS_DB=<库文件绝对路径> 后重启服务（Docker 部署在 .env 写 U8CO_STATS_DB=/data/stats.db）"
_KEY_ID = re.compile(r"[0-9a-f]{16}\Z")

# 接口标识 → （中文名, 是否写入），见 co_routes.route_catalog。
Catalog = Mapping[str, tuple[str, bool]]


def open_stats(env: Mapping[str, str]) -> StatsStore | None:
    """没启用统计时为 None。"""
    try:
        config = load_stats_config(env)
    except SystemExit as exc:
        raise KeyFileError(str(exc), "stats_not_configured") from None
    return StatsStore(config.db) if config.db else None


def _read(store: StatsStore, fetch, empty):
    # 库还没建出来（刚启用、服务没启动过）算没有数据。
    if not os.path.exists(store.path):
        return empty
    try:
        return fetch()
    except sqlite3.Error as exc:
        raise KeyFileError(f"统计库读取失败: {type(exc).__name__}: {exc}", "file_error") from None


def stamp(hour: str) -> str:
    return f"{hour}:00:00Z"


def key_last_used(env: Mapping[str, str]) -> dict[str, str] | None:
    """密钥编号 → 最后有调用的时间（精确到小时）；没启用统计时为 None。"""
    store = open_stats(env)
    if store is None:
        return None
    found: dict[str, str] = {}
    for caller, hour in _read(store, store.last_hours, {}).items():
        client = caller.partition("/")[2]
        if _KEY_ID.fullmatch(client):
            found[client] = max(stamp(hour), found.get(client, ""))
    return found


@dataclass(frozen=True)
class Window:
    """最近 days 天（含当前小时，UTC）。"""

    days: int
    now: datetime

    @property
    def start(self) -> datetime:
        return self.now - timedelta(hours=self.days * 24 - 1)

    @property
    def hours(self) -> tuple[str, str]:
        return hour_of(self.start), hour_of(self.now)

    def head(self) -> dict:
        return {"ok": True, "from": self.hours[0], "to": self.hours[1], "days": self.days}


@dataclass(frozen=True)
class Identities:
    """信任项名称和密钥（编号 → 名称），用来判断一个调用方属于哪一类。"""

    trust_names: frozenset[str] = frozenset()
    keys: Mapping[str, str] = field(default_factory=dict)

    def split(self, caller: str) -> tuple[str | None, str, str]:
        """统计里的调用方（名称 或 名称/客户端） → （名称, 类别, 密钥编号或空串）。"""
        name, _, client = caller.partition("/")
        if not name:
            return None, OTHER, ""
        if name in self.trust_names:
            return name, OIDC, ""
        if _KEY_ID.fullmatch(client) or name in self.keys.values():
            return name, KEY, client if _KEY_ID.fullmatch(client) else ""
        return name, OTHER, ""


@dataclass
class _Tally:
    bucket: Bucket = field(default_factory=Bucket)
    last: str = ""
    writes: int = 0

    def add(self, bucket: Bucket, last: str, write: bool) -> None:
        self.bucket.merge(bucket)
        self.last = max(self.last, last)
        self.writes += bucket.count if write else 0

    @property
    def failures(self) -> int:
        return self.bucket.err_4xx + self.bucket.err_5xx


@dataclass
class _Caller:
    kind: str
    total: _Tally = field(default_factory=_Tally)
    operations: Counter = field(default_factory=Counter)
    accounts: set = field(default_factory=set)
    keys: dict = field(default_factory=dict)


@dataclass(frozen=True)
class Source:
    store: StatsStore
    catalog: Catalog
    identities: Identities
    only: str | None = None

    def rows(self, window: Window) -> list[tuple]:
        """(名称, 类别, 密钥编号, endpoint, account, 最后小时, 桶)，按 only 过滤。"""
        found = _read(self.store, lambda: self.store.detail(window.hours), [])
        rows = [(*self.identities.split(row[0]), *row[1:]) for row in found]
        return [row for row in rows if self.only is None or row[0] == self.only]

    def title(self, endpoint: str) -> str:
        return self.catalog.get(endpoint, (endpoint, False))[0]

    def is_write(self, endpoint: str) -> bool:
        return self.catalog.get(endpoint, ("", False))[1]


def callers(source: Source, window: Window) -> dict:
    found: dict[str | None, _Caller] = {}
    for name, kind, key_id, endpoint, account, last, bucket in source.rows(window):
        one = found.setdefault(name, _Caller(kind))
        one.total.add(bucket, last, source.is_write(endpoint))
        one.operations[endpoint] += bucket.count
        one.accounts.update(item for item in account.split(",") if item)
        if key_id:
            one.keys.setdefault(key_id, _Tally()).add(bucket, last, False)
    ordered = sorted(found.items(), key=lambda item: (-item[1].total.bucket.count, item[0] or ""))
    return {**window.head(), "callers": [_caller_out(source, name, one) for name, one in ordered]}


def _caller_out(source: Source, name: str | None, one: _Caller) -> dict:
    top = sorted(one.operations.items(), key=lambda item: (-item[1], item[0]))[:TOP_OPERATIONS]
    out = {
        "name": name,
        "kind": one.kind,
        "calls": one.total.bucket.count,
        "writes": one.total.writes,
        "failures": one.total.failures,
        "last_call_at": stamp(one.total.last),
        "operations": [{"endpoint": key, "title": source.title(key), "calls": calls} for key, calls in top],
        "accounts": sorted(one.accounts),
    }
    if one.kind == KEY:
        out["keys"] = [
            {"id": key_id, "calls": tally.bucket.count, "last_used_at": stamp(tally.last)}
            for key_id, tally in sorted(one.keys.items())
        ]
    return out


def usage(source: Source, window: Window) -> dict:
    found: dict[str, _Tally] = {}
    total = _Tally()
    for *_who, endpoint, _account, last, bucket in source.rows(window):
        found.setdefault(endpoint, _Tally()).add(bucket, last, False)
        total.add(bucket, last, source.is_write(endpoint))
    ordered = sorted(found.items(), key=lambda item: (-item[1].bucket.count, item[0]))
    return {
        **window.head(),
        "caller": source.only,
        "operations": [_operation_out(source, endpoint, tally) for endpoint, tally in ordered],
        "total": {"calls": total.bucket.count, "writes": total.writes, "failures": total.failures},
    }


def _operation_out(source: Source, endpoint: str, tally: _Tally) -> dict:
    bucket = tally.bucket
    return {
        "endpoint": endpoint,
        "title": source.title(endpoint),
        "write": source.is_write(endpoint),
        "calls": bucket.count,
        "errors_4xx": bucket.err_4xx,
        "errors_5xx": bucket.err_5xx,
        "failures": tally.failures,
        "avg_ms": round(bucket.sum_ms / bucket.count, 1) if bucket.count else None,
        "p95_ms": percentile(bucket, 95),
        "last_call_at": stamp(tally.last),
    }
