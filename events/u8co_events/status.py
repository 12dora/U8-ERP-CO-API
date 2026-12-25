"""各（账套, 类型）的轮询状态：读取状态库，供服务、健康检查与只读查询共用。"""

from __future__ import annotations

import sqlite3
from collections.abc import Collection
from dataclasses import dataclass
from datetime import UTC, datetime

# 每个（账套, 类型）的快照数：单据在 snapshot，附加数据源在 entity_snap。
STATUS_SQL = (
    "SELECT t.account, t.type, t.watermark, "
    "(SELECT COUNT(*) FROM snapshot s WHERE s.account = t.account AND s.type = t.type) + "
    "(SELECT COUNT(*) FROM entity_snap e WHERE e.account = t.account AND e.type = t.type), "
    "t.last_poll_at, t.last_ok_at, t.last_scan_at, t.last_error, t.scan_error, "
    "t.watermark_reset_at, t.watermark_reset "
    "FROM type_state t ORDER BY t.account, t.type"
)


@dataclass(frozen=True)
class TypeStatus:
    account: str
    type: str
    watermark: str | None
    snapshots: int
    last_poll_at: str | None
    last_ok_at: str | None
    last_scan_at: str | None
    last_error: str | None
    # 最近一次删除扫描失败的原因；扫描成功后清空（增量轮询成功不清它）。
    scan_error: str | None = None
    # 最近一次发现水位倒退（库被还原等）的时间和「旧水位->新水位」，不自动清除。
    watermark_reset_at: str | None = None
    watermark_reset: str | None = None


def parse_utc(ts: str | None) -> datetime | None:
    """状态库里的时间文本；空或解析不了为 None，不带时区的按 UTC。"""
    if not ts:
        return None
    try:
        got = datetime.fromisoformat(ts)
    except ValueError:
        return None
    return got if got.tzinfo else got.replace(tzinfo=UTC)


def query_status(db: sqlite3.Connection, pairs: Collection[tuple[str, str]] | None = None) -> list[TypeStatus]:
    """每个（账套, 类型）的状态。pairs 给了就只返回这些（配置里去掉的类型留下的旧行不算）。"""
    rows = db.execute(STATUS_SQL).fetchall()
    result = [TypeStatus(r[0], r[1], r[2], int(r[3]), *r[4:11]) for r in rows]
    if pairs is None:
        return result
    wanted = set(pairs)
    return [st for st in result if (st.account, st.type) in wanted]
