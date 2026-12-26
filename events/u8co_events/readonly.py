"""只读查看状态库：给健康检查和 status 命令用。

用 file:...?mode=ro 打开，再加 PRAGMA query_only：不建库、不建表、不迁移、不拿写锁，
和轮询线程、发布线程的写入互不影响（WAL 下读不阻塞写）。库文件不存在时直接报错，不会新建。
查询与 state.Store 共用（status.StateReader）。要求库已是当前版本（服务启动时迁移）。
"""

from __future__ import annotations

import sqlite3
from collections.abc import Collection
from pathlib import Path

from u8co_events.status import StateReader


class ReadOnlyState(StateReader):
    def __init__(self, path: str | Path, accounts: Collection[str] | None = None) -> None:
        self._accounts = None if accounts is None else frozenset(accounts)
        target = Path(path).resolve()
        # 没有 -wal 文件就没有进程开着这个库。这时按不变的文件读：普通只读方式会留下归当前账户的 -wal、-shm。
        still = "" if Path(f"{target}-wal").exists() else "&immutable=1"
        uri = f"{target.as_uri()}?mode=ro{still}"
        self._db = sqlite3.connect(uri, uri=True, timeout=5, isolation_level=None)
        self._db.execute("PRAGMA query_only = 1")

    def close(self) -> None:
        self._db.close()
