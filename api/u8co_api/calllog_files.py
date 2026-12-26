"""审计的按日文件：U8CO_AUDIT_DIR 下每天一个 audit-YYYY-MM-DD.jsonl，日期取 U8CO_TIMEZONE 的本地日。

换日（和启动）时把更早的 .jsonl 压成 .jsonl.gz，并按文件名里的日期删除超过保留天数的 .jsonl.gz，其它文件不碰。
写入失败不抛给请求：向标准错误报告，同一进程每分钟最多一条。
"""

from __future__ import annotations

import gzip
import logging
import os
import re
import sys
import time
from collections.abc import Callable, Iterator
from datetime import date, datetime, tzinfo
from pathlib import Path

from u8co_api import secure_files

DEFAULT_RETENTION_DAYS = 180
# Windows 上 os.open 缺省是文本模式，会改写换行（压缩文件会损坏）。
_BINARY = getattr(os, "O_BINARY", 0)
_MAX_RETENTION_DAYS = 3660
_REPORT_INTERVAL = 60.0
_NAME = re.compile(r"^audit-(\d{4}-\d{2}-\d{2})\.jsonl(\.gz)?\Z")


def parse_audit_dir(raw: str) -> str:
    """U8CO_AUDIT_DIR：空为不启用，否则必须是绝对路径。"""
    if raw and not os.path.isabs(raw):
        raise SystemExit(f"U8CO_AUDIT_DIR 必须是绝对路径: {raw!r}")
    return raw


def parse_retention(raw: str) -> int:
    """U8CO_AUDIT_RETENTION_DAYS：1 到 3660 的整数，空为 180。"""
    if raw == "":
        return DEFAULT_RETENTION_DAYS
    try:
        value = int(raw)
    except ValueError:
        value = 0
    if not 1 <= value <= _MAX_RETENTION_DAYS:
        raise SystemExit(f"U8CO_AUDIT_RETENTION_DAYS 必须是 1 到 {_MAX_RETENTION_DAYS} 的整数: {raw!r}")
    return value


def _file_day(path: Path) -> tuple[date, bool] | None:
    """文件名里的日期和是否已压缩；不是审计文件或日期不合法时为 None。"""
    match = _NAME.fullmatch(path.name)
    if match is None:
        return None
    try:
        return date.fromisoformat(match.group(1)), match.group(2) is not None
    except ValueError:
        return None


def audit_files(directory: str, since: date) -> list[Path]:
    """目录里日期不早于 since 的审计文件（含已压缩的），新的在前。"""
    found = []
    for path in Path(directory).iterdir():
        info = _file_day(path)
        if info is not None and info[0] >= since:
            found.append((info[0], not info[1], path))
    return [path for _day, _plain, path in sorted(found, reverse=True)]


def audit_lines(path: Path) -> Iterator[str]:
    """一个审计文件里的行。"""
    opened = gzip.open if path.suffix == ".gz" else open
    with opened(path, "rt", encoding="utf-8", errors="replace") as handle:
        yield from handle


class DailyFileHandler(logging.Handler):
    """把每条审计行追加到当天的文件。同一把锁串行化事件循环和线程里的写入与整理。"""

    def __init__(
        self,
        directory: str,
        retention_days: int,
        zone: tzinfo,
        clock: Callable[[], datetime] | None = None,
    ) -> None:
        super().__init__()
        self._dir = Path(directory)
        self._retention = retention_days
        self._now = clock or (lambda: datetime.now(zone))
        self._last_report: float | None = None
        self._day: date | None = None
        try:
            self._make_dir()
        except OSError as exc:
            self._report(exc)
        self._rotate(self._now().date())

    def emit(self, record: logging.LogRecord) -> None:
        try:
            today = self._now().date()
            if today != self._day:
                self._rotate(today)
            self._append(today, (self.format(record) + "\n").encode("utf-8"))
        except Exception as exc:  # 审计写失败不能影响请求
            self._report(exc)

    def _make_dir(self) -> None:
        self._dir.mkdir(mode=0o750, parents=True, exist_ok=True)

    def _append(self, day: date, data: bytes) -> None:
        path = self._dir / f"audit-{day.isoformat()}.jsonl"
        flags = os.O_WRONLY | os.O_APPEND | os.O_CREAT | _BINARY
        try:
            fd = os.open(path, flags, 0o640)
        except FileNotFoundError:
            self._make_dir()
            fd = os.open(path, flags, 0o640)
        try:
            view = memoryview(data)
            while view:
                view = view[os.write(fd, view) :]
        finally:
            os.close(fd)

    def _rotate(self, today: date) -> None:
        # 先记下今天：整理中途出错也不会每个请求都重来。
        self._day = today
        try:
            names = sorted(self._dir.iterdir())
        except OSError as exc:
            self._report(exc)
            return
        for path in names:
            info = _file_day(path)
            if info is None:
                continue
            try:
                self._tidy(path, info, today)
            except OSError as exc:
                self._report(exc)

    def _tidy(self, path: Path, info: tuple[date, bool], today: date) -> None:
        day, packed = info
        if packed:
            if (today - day).days > self._retention:
                path.unlink()
        elif day < today:
            self._compress(path)

    def _compress(self, path: Path) -> None:
        # 先写临时文件再改名，成功后才删原文件。临时文件名不匹配审计文件名，整理不会碰它。
        # 同一天已有压缩文件（时钟或时区回拨后又写了这一天）时接在它后面，成为多段 gzip，不丢原有记录。
        target = path.with_name(path.name + ".gz")
        temp = path.with_name(path.name + ".gz.tmp")
        fd = os.open(temp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC | _BINARY, 0o640)
        try:
            with os.fdopen(fd, "wb") as out:
                if target.exists():
                    with target.open("rb") as old:
                        while chunk := old.read(1 << 20):
                            out.write(chunk)
                with path.open("rb") as src, gzip.GzipFile(fileobj=out, mode="wb", compresslevel=6) as zipped:
                    while chunk := src.read(1 << 20):
                        zipped.write(chunk)
                out.flush()
                os.fsync(out.fileno())
            secure_files.publish(temp, target)
        except BaseException:
            temp.unlink(missing_ok=True)
            raise
        path.unlink()

    def _report(self, exc: BaseException) -> None:
        now = time.monotonic()
        if self._last_report is not None and now - self._last_report < _REPORT_INTERVAL:
            return
        self._last_report = now
        try:
            sys.stderr.write(f"审计文件写入或整理失败（{self._dir}）: {type(exc).__name__}: {exc}\n")
            sys.stderr.flush()
        except Exception:  # 标准错误也写不了时只能放弃
            pass
