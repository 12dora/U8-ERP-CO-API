"""只读查看状态库：给健康检查和 status 命令用。

用 file:...?mode=ro 打开，再加 PRAGMA query_only：不建库、不建表、不迁移、不拿写锁，
和轮询线程、发布线程的写入互不影响（WAL 下读不阻塞写）。库文件不存在时直接报错，不会新建。
状态查询与 state.Store 共用（status.query_status）。要求库已是当前版本（服务启动时迁移）。
"""

from __future__ import annotations

import sqlite3
from collections.abc import Collection
from pathlib import Path

from u8co_events.status import TypeStatus, query_status


class ReadOnlyState:
    def __init__(self, path: str | Path) -> None:
        uri = Path(path).resolve().as_uri() + "?mode=ro"
        self._db = sqlite3.connect(uri, uri=True, timeout=5, isolation_level=None)
        self._db.execute("PRAGMA query_only = 1")

    def close(self) -> None:
        self._db.close()

    def outbox_size(self) -> int:
        return int(self._db.execute("SELECT COUNT(*) FROM outbox").fetchone()[0])

    def status(self, pairs: Collection[tuple[str, str]] | None = None) -> list[TypeStatus]:
        return query_status(self._db, pairs)
