"""/healthz 的 bridge 字段：后台线程定时探测缺省桥的 /u8co/v1/health，请求只读最近一次的结果，不等桥。

应答如何判定见 bridge_state；第一次探测完成之前是 pending。状态改变时记一行日志（含处理办法），不逐次记。
探测函数由调用方注入，测试不访问网络。
每次探测在一次性的守护线程里跑，等它最多 PROBE_DEADLINE 秒（单调时钟，含解析、建连、等响应头）：探测在绝对截止时刻之前
没有完成就记 unreachable，完成时刻晚于截止时刻的结果一律丢弃，与等待结束时线程是否已退出无关；
而且这个探测线程没退出之前不再起新的（同一个监视器最多一个在途探测，慢的解析、建连不会堆出一串线程）。
每个工作线程有自己的停止信号，发布结果前再看一次：停止后才返回的探测不会写结果，也不会与重启后的线程并行发布；
停不下来的工作线程记在 _retiring 里直到退出。
"""

from __future__ import annotations

import logging
import threading
import time
from collections.abc import Callable
from datetime import datetime, timezone
from typing import NamedTuple

from u8co_api.bridge_state import CLOCK_NOTICE, OK, PENDING, HealthReply, describe, state_of

# 两次探测的间隔（秒）。单次探测的总时限是 PROBE_DEADLINE。
INTERVAL = 30.0
# stop 等工作线程退出的最长时间（秒）。
JOIN_TIMEOUT = 5.0
# 一次探测的总时限（秒）。
PROBE_DEADLINE = 3.0

_log = logging.getLogger("u8co.api")


_LATE = HealthReply(None, error="超时")


def _note(before: str, reply: HealthReply) -> None:
    # 启动后第一次探测就正常的只记 info；恢复正常与出现问题同样按 warning 记，缺省日志级别下都看得到。
    quiet = before == PENDING and state_of(reply) == OK and abs(reply.skew or 0) <= CLOCK_NOTICE
    _log.log(logging.INFO if quiet else logging.WARNING, "%s", describe(reply))


def _utc_now() -> datetime:
    return datetime.now(timezone.utc)


class _Worker(NamedTuple):
    thread: threading.Thread
    stop: threading.Event


class _Probe:
    """一次探测的结果盒：探测线程先写 reply，再写 done_at（完成时刻，单调时钟）；等的一方见到 done_at 才读 reply。"""

    def __init__(self) -> None:
        self.reply = HealthReply(None)
        self.done_at: float | None = None
        self.thread: threading.Thread | None = None


class Timing(NamedTuple):
    """探测节奏：两次探测的间隔、停止时等工作线程退出的时限、单次探测的期限（秒）。"""

    interval: float = INTERVAL
    join_timeout: float = JOIN_TIMEOUT
    probe_deadline: float = PROBE_DEADLINE


class BridgeWatch:
    def __init__(
        self,
        probe: Callable[[], HealthReply],
        timing: Timing = Timing(),
        now: Callable[[], datetime] = _utc_now,
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._probe = probe
        self._interval = timing.interval
        self._now = now
        self._join_timeout = timing.join_timeout
        self._deadline = timing.probe_deadline
        self._clock = clock
        self._lock = threading.Lock()  # 保护 _state、_at，发布结果时持有
        self._control = threading.Lock()  # 串行化 start、stop
        self._probing = threading.Lock()  # 保护 _outstanding
        self._state = PENDING
        self._at: str | None = None
        self._worker: _Worker | None = None
        self._retiring: list[_Worker] = []
        self._outstanding: _Probe | None = None

    def snapshot(self) -> tuple[str, str | None]:
        """（bridge 字段值，最近一次探测的时间 UTC ISO 8601 Z）。还没探测过时为（pending，None）。"""
        with self._lock:
            return self._state, self._at

    def refresh(self, stop: threading.Event | None = None) -> None:
        """探测一次并记下结果，不抛出任何异常：探测抛出、超过总时限、上一个探测还没退出的都按 unreachable 记；
        取时间失败时这一轮不发布。给了 stop 且发布前它已置位（线程已被停掉）就不发布。"""
        reply = self._probed()
        state = state_of(reply)
        try:
            stamp = self._now().astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        except Exception as exc:
            _log.warning("取探测时间失败：%s", type(exc).__name__)
            return
        with self._lock:
            if stop is not None and stop.is_set():
                return
            before, self._state, self._at = self._state, state, stamp
        if state != before:
            _note(before, reply)

    def _probed(self) -> HealthReply:
        with self._probing:
            last = self._outstanding
            if last is not None and last.thread is not None and last.thread.is_alive():
                return _LATE
            box = _Probe()
            deadline = self._clock() + self._deadline
            box.thread = threading.Thread(target=self._probe_into, args=(box,), name="u8co-bridge-probe", daemon=True)
            self._outstanding = box
            box.thread.start()
        box.thread.join(timeout=max(deadline - self._clock(), 0.0))
        done = box.done_at
        if done is None or done > deadline:
            return _LATE
        return box.reply

    def _probe_into(self, box: _Probe) -> None:
        try:
            box.reply = self._probe()
        except Exception as exc:
            box.reply = HealthReply(None, error=type(exc).__name__)
        box.done_at = self._clock()

    def start(self) -> None:
        with self._control:
            self._retiring = [item for item in self._retiring if item.thread.is_alive()]
            current = self._worker
            if current is not None:
                return
            stop = threading.Event()
            thread = threading.Thread(target=self._run, args=(stop,), name="u8co-bridge-watch", daemon=True)
            self._worker = _Worker(thread, stop)
            thread.start()

    def stop(self) -> None:
        with self._control:
            self._retiring = [item for item in self._retiring if item.thread.is_alive()]
            current, self._worker = self._worker, None
            if current is None:
                return
            current.stop.set()
            # 单次探测最多等 PROBE_DEADLINE 秒，这里最多再等 join_timeout 秒（线程是 daemon，进程退出时不拖）。
            # 线程还没退出就记进 _retiring 直到退出：它的停止信号已置位，不会再发布；之后 start 另起新线程，旧线程各用各的信号。
            current.thread.join(timeout=self._join_timeout)
            if current.thread.is_alive():
                self._retiring.append(current)

    def _run(self, stop: threading.Event) -> None:
        while not stop.is_set():
            self.refresh(stop)
            stop.wait(self._interval)
