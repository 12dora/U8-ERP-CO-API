"""调用统计的配置（环境变量）。

U8CO_STATS_DB：SQLite 库文件的绝对路径；不设或写 off 时停用。本服务没有缺省数据目录。
U8CO_STATS_FLUSH_SECONDS：落库间隔，缺省 30。
U8CO_STATS_RETENTION_DAYS：保留天数，缺省 400。
"""

from __future__ import annotations

import os
from collections.abc import Mapping
from dataclasses import dataclass

DEFAULT_FLUSH_SECONDS = 30
DEFAULT_RETENTION_DAYS = 400


@dataclass(frozen=True)
class StatsConfig:
    # 空串表示停用。
    db: str = ""
    flush_seconds: int = DEFAULT_FLUSH_SECONDS
    retention_days: int = DEFAULT_RETENTION_DAYS


def load_stats_config(env: Mapping[str, str]) -> StatsConfig:
    return StatsConfig(
        db=_db(env.get("U8CO_STATS_DB", "").strip()),
        flush_seconds=_bounded(env, "U8CO_STATS_FLUSH_SECONDS", DEFAULT_FLUSH_SECONDS, 3600),
        retention_days=_bounded(env, "U8CO_STATS_RETENTION_DAYS", DEFAULT_RETENTION_DAYS, 3660),
    )


def _db(raw: str) -> str:
    if raw == "" or raw.lower() == "off":
        return ""
    # 路径写错（相对路径）让进程起不来；目录不可写只让统计降级，见 co_stats。
    if not os.path.isabs(raw):
        raise SystemExit("U8CO_STATS_DB 只能是 off 或绝对路径")
    return raw


def _bounded(env: Mapping[str, str], name: str, default: int, high: int) -> int:
    raw = env.get(name, "").strip()
    if raw == "":
        return default
    try:
        value = int(raw)
    except ValueError:
        value = 0
    if not 1 <= value <= high:
        raise SystemExit(f"{name} 必须是 1 到 {high} 的整数")
    return value
