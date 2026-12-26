"""各（账套, 类型）的轮询状态和出箱的积压：读取状态库，供服务、健康检查与只读查询共用。"""

from __future__ import annotations

import json
import sqlite3
from collections.abc import Collection
from dataclasses import dataclass
from datetime import UTC, datetime
from typing import Any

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


# 状态库里有内容的判断，按表。
_FILLED = {
    "type_state": "SELECT 1 FROM type_state WHERE watermark IS NOT NULL LIMIT 1",
    "snapshot": "SELECT 1 FROM snapshot LIMIT 1",
    "entity_snap": "SELECT 1 FROM entity_snap LIMIT 1",
    "outbox": "SELECT 1 FROM outbox LIMIT 1",
}


@dataclass(frozen=True)
class OutboxHead:
    """出箱首条：最早还没发出的事件。"""

    seq: int
    account: str
    type: str
    id: int
    # 单据号；没有单据 ID 的附加数据源为实体键。
    code: str | None
    kind: str
    created_at: str


class StateReader:
    """读写连接（state.Store）和只读连接（readonly.ReadOnlyState）共用的查询。

    accounts 是配置里的账套，None 为不限：出箱只算、只发这些账套的事件。去掉的账套没发出的事件留在库里，
    账套加回后接着发。
    """

    _db: sqlite3.Connection
    _accounts: frozenset[str] | None

    def _scope(self) -> tuple[str, tuple[str, ...]]:
        """出箱查询的账套条件和参数。"""
        if self._accounts is None:
            return "", ()
        return f" WHERE account IN ({','.join('?' * len(self._accounts))})", tuple(sorted(self._accounts))

    def outbox_size(self) -> int:
        where, params = self._scope()
        return int(self._db.execute("SELECT COUNT(*) FROM outbox" + where, params).fetchone()[0])

    def outbox_kept(self) -> dict[str, int]:
        """不在配置里的账套各留着多少事件。"""
        if self._accounts is None:
            return {}
        rows = self._db.execute("SELECT account, COUNT(*) FROM outbox GROUP BY account ORDER BY account").fetchall()
        return {str(row[0]): int(row[1]) for row in rows if row[0] not in self._accounts}

    def outbox_head(self) -> OutboxHead | None:
        where, params = self._scope()
        row = self._db.execute(
            f"SELECT seq, account, type, doc_id, kind, created_at, payload, entity_key FROM outbox{where} ORDER BY seq LIMIT 1",
            params,
        ).fetchone()
        if row is None:
            return None
        doc_id = int(row[3])
        body: dict[str, Any] = json.loads(row[6])
        code = body.get("code") or (None if doc_id else row[7])
        return OutboxHead(int(row[0]), row[1], row[2], doc_id, code, row[4], row[5])

    def is_fresh(self) -> bool:
        """全新（或丢失后重建）的状态库：没有任何水位、快照（含附加数据源的）和待发事件。

        main 用它配合 Redis 判断是不是状态卷丢了：库是新的但流已存在，就不能悄悄重新回填。
        """
        # 只读打开的可能是还没升级的旧结构，没有后加的表。
        have = {row[0] for row in self._db.execute("SELECT name FROM sqlite_master WHERE type = 'table'").fetchall()}
        return not any(
            self._db.execute(query).fetchone() for table, query in _FILLED.items() if table in have
        )

    def status(self, pairs: Collection[tuple[str, str]] | None = None) -> list[TypeStatus]:
        """每个（账套, 类型）的状态，见 query_status。"""
        return query_status(self._db, pairs)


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
