"""调用统计的记录器：请求线程只往内存里累加，后台线程每隔一段时间落库。

落库失败时数据留在内存里下次重试；内存里的键数有上限，超出的请求只计入 dropped。
状态：disabled（未配置）、ok、degraded（最近一次落库或清理失败）。记录和落库都不抛异常。
"""

from __future__ import annotations

import logging
import re
import sqlite3
import threading
from collections.abc import Callable
from datetime import datetime, timedelta, timezone

from u8co_api.co_stats_bucket import Bucket, Sample
from u8co_api.co_stats_config import StatsConfig
from u8co_api.co_stats_store import Key, StatsStore

HOUR_FORMAT = "%Y-%m-%dT%H"
# 内存里最多暂存的键数（小时 × 接口 × 报表 × 调用方 × 账套）。
MAX_PENDING = 5000
# 停机时等后台线程结束的最长时间（秒）。
STOP_WAIT = 10.0
_PRUNE_EVERY = timedelta(days=1)
_PATH = re.compile(r"[^\s'\"]*[/\\][^\s'\"]*")
_ERROR_MAX = 160


def utc_now() -> datetime:
    return datetime.now(timezone.utc)


class StatsRecorder:
    def __init__(
        self,
        config: StatsConfig,
        *,
        max_keys: int = MAX_PENDING,
        clock: Callable[[], datetime] = utc_now,
    ) -> None:
        self.store = StatsStore(config.db) if config.db else None
        self._config = config
        self._max_keys = max_keys
        self.clock = clock
        # _lock 只护内存里的几项，持有时间很短；_flush_lock 让落库串行。
        self._lock = threading.Lock()
        self._flush_lock = threading.Lock()
        self._pending: dict[Key, Bucket] = {}
        self._dropped = 0
        self._last_flush: datetime | None = None
        self._error: str | None = None
        self._pruned_at: datetime | None = None
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None

    @property
    def enabled(self) -> bool:
        return self.store is not None

    def record(self, sample: Sample) -> None:
        if not self.enabled:
            return
        hour = self.clock().strftime(HOUR_FORMAT)
        key = (hour, sample.endpoint, sample.report, sample.caller, sample.account)
        with self._lock:
            bucket = self._pending.get(key)
            if bucket is None:
                if len(self._pending) >= self._max_keys:
                    self._dropped += 1
                    return
                bucket = self._pending[key] = Bucket()
            bucket.add(sample)

    def flush(self) -> bool:
        """把内存里的汇总写进库，到期时清理过期行。成功返回 True。"""
        if self.store is None:
            return False
        with self._flush_lock:
            batch = self._take()
            now = self.clock()
            try:
                self.store.write(batch)
            except Exception as exc:
                self._restore(batch)
                self._failed(exc)
                return False
            self._last_flush = now
            try:
                self._prune(now)
            except Exception as exc:
                self._failed(exc)
                return False
            self._recovered()
            return True

    def _take(self) -> dict[Key, Bucket]:
        with self._lock:
            batch, self._pending = self._pending, {}
        return batch

    def _restore(self, batch: dict[Key, Bucket]) -> None:
        with self._lock:
            for key, bucket in batch.items():
                current = self._pending.get(key)
                if current is not None:
                    current.merge(bucket)
                elif len(self._pending) < self._max_keys:
                    self._pending[key] = bucket
                else:
                    self._dropped += bucket.count

    def _prune(self, now: datetime) -> None:
        if self._pruned_at is not None and now - self._pruned_at < _PRUNE_EVERY:
            return
        cutoff = now - timedelta(days=self._config.retention_days)
        self.store.prune(cutoff.strftime(HOUR_FORMAT))
        self._pruned_at = now

    def _failed(self, exc: Exception) -> None:
        text = short_error(exc)
        if self._error is None:
            logging.getLogger("u8co.api").warning("调用统计落库失败，数据暂存内存: %s", text)
        self._error = text

    def _recovered(self) -> None:
        if self._error is not None:
            logging.getLogger("u8co.api").info("调用统计落库已恢复")
        self._error = None

    def health(self) -> dict:
        with self._lock:
            pending, dropped = len(self._pending), self._dropped
        error = self._error
        state = "disabled" if not self.enabled else "ok" if error is None else "degraded"
        flushed = self._last_flush
        return {
            "state": state,
            "last_flush": None if flushed is None else flushed.strftime("%Y-%m-%dT%H:%M:%SZ"),
            "last_error": error,
            "pending_keys": pending,
            "dropped": dropped,
        }

    def start(self) -> None:
        if not self.enabled or self._thread is not None:
            return
        self._stop.clear()
        self._thread = threading.Thread(target=self._loop, name="u8co-stats", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        """停后台线程并做最后一次落库。线程卡在磁盘上没退出时不再等。"""
        self._stop.set()
        thread, self._thread = self._thread, None
        if thread is not None:
            thread.join(STOP_WAIT)
            if thread.is_alive():
                return
        self.flush()

    def _loop(self) -> None:
        # 启动时先落一次：建表，库不可写马上反映到健康状态。
        self.flush()
        while not self._stop.wait(self._config.flush_seconds):
            self.flush()


def short_error(exc: Exception) -> str:
    """健康检查里给的错误说明：异常类型加简短原因，不带路径。"""
    if isinstance(exc, sqlite3.Error):
        reason = str(exc)
    elif isinstance(exc, OSError):
        reason = exc.strerror or ""
    else:
        reason = ""
    name = type(exc).__name__
    reason = _PATH.sub("…", reason)[:_ERROR_MAX]
    return f"{name}: {reason}" if reason else name


def build_recorder(config: StatsConfig | None) -> StatsRecorder:
    """没有统计配置或没配库路径时得到停用的记录器。"""
    return StatsRecorder(config or StatsConfig())
