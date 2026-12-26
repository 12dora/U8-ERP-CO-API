"""审计按日文件：换日、压缩、保留期、写失败和环境变量校验。时钟注入，不依赖真实日期。"""

from __future__ import annotations

import gzip
import json
import logging
import os
import sys
import threading
from types import SimpleNamespace
from datetime import date, datetime, timedelta, timezone

import pytest
from u8co_api import calllog_files
from u8co_api.calllog_files import DailyFileHandler, parse_audit_dir, parse_retention
from u8co_api.calllog import configure_audit
from u8co_api.config import load_settings

ZONE = timezone(timedelta(hours=8))


class Clock:
    def __init__(self, day: str, hour: int = 12) -> None:
        self.now = datetime.fromisoformat(f"{day}T{hour:02d}:00:00").replace(tzinfo=ZONE)

    def __call__(self) -> datetime:
        return self.now

    def set(self, day: str, hour: int = 12) -> None:
        self.now = datetime.fromisoformat(f"{day}T{hour:02d}:00:00").replace(tzinfo=ZONE)


def _record(text: str) -> logging.LogRecord:
    return logging.LogRecord("u8co.audit", logging.INFO, __file__, 1, text, None, None)


def _handler(directory, clock: Clock, retention: int = 400) -> DailyFileHandler:
    handler = DailyFileHandler(str(directory), retention, ZONE, clock)
    handler.setFormatter(logging.Formatter("%(message)s"))
    return handler


def _names(directory) -> list[str]:
    return sorted(path.name for path in directory.iterdir())


def _gz(path) -> str:
    with gzip.open(path, "rt", encoding="utf-8") as handle:
        return handle.read()


def test_lines_go_to_the_file_of_the_local_day(tmp_path) -> None:
    clock = Clock("2026-03-05", hour=23)
    handler = _handler(tmp_path / "audit", clock)
    handler.handle(_record('{"endpoint":"/a"}'))
    clock.set("2026-03-06", hour=0)
    handler.handle(_record('{"endpoint":"/b"}'))
    folder = tmp_path / "audit"
    assert _gz(folder / "audit-2026-03-05.jsonl.gz") == '{"endpoint":"/a"}\n'
    assert (folder / "audit-2026-03-06.jsonl").read_text(encoding="utf-8") == '{"endpoint":"/b"}\n'
    assert _names(folder) == ["audit-2026-03-05.jsonl.gz", "audit-2026-03-06.jsonl"]


def test_day_change_compresses_earlier_plain_files_only(tmp_path) -> None:
    (tmp_path / "audit-2026-03-01.jsonl").write_text("one\n", encoding="utf-8")
    (tmp_path / "audit-2026-03-02.jsonl").write_text("two\n", encoding="utf-8")
    (tmp_path / "audit-2026-03-05.jsonl").write_text("today\n", encoding="utf-8")
    (tmp_path / "audit-2026-03-09.jsonl").write_text("future\n", encoding="utf-8")
    clock = Clock("2026-03-05")
    handler = _handler(tmp_path, clock)
    assert _names(tmp_path) == [
        "audit-2026-03-01.jsonl.gz",
        "audit-2026-03-02.jsonl.gz",
        "audit-2026-03-05.jsonl",
        "audit-2026-03-09.jsonl",
    ]
    assert _gz(tmp_path / "audit-2026-03-01.jsonl.gz") == "one\n"
    handler.handle(_record("line"))
    assert (tmp_path / "audit-2026-03-05.jsonl").read_text(encoding="utf-8") == "today\nline\n"
    clock.set("2026-03-06")
    handler.handle(_record("next"))
    assert _gz(tmp_path / "audit-2026-03-05.jsonl.gz") == "today\nline\n"
    assert (tmp_path / "audit-2026-03-09.jsonl").read_text(encoding="utf-8") == "future\n"


def test_retention_deletes_only_old_compressed_audit_files(tmp_path) -> None:
    old, past, edge, kept = "2025-01-01", "2025-01-30", "2025-01-31", "2025-02-01"
    for name in (old, past, edge, kept):
        with gzip.open(tmp_path / f"audit-{name}.jsonl.gz", "wt", encoding="utf-8") as handle:
            handle.write("x\n")
    others = [
        "notes.txt",
        "audit-2020-01-01.log",
        "audit-2020-01-01.jsonl.gz.tmp",
        "audit-latest.jsonl.gz",
        "audit-2020-13-45.jsonl.gz",
        "xaudit-2020-01-01.jsonl.gz",
    ]
    for name in others:
        (tmp_path / name).write_text("keep\n", encoding="utf-8")
    _handler(tmp_path, Clock("2026-03-07"), retention=400)
    assert (date(2026, 3, 7) - date(2025, 1, 31)).days == 400
    assert (date(2026, 3, 7) - date(2025, 1, 30)).days == 401
    assert _names(tmp_path) == sorted([f"audit-{edge}.jsonl.gz", f"audit-{kept}.jsonl.gz", *others])
    for name in others:
        assert (tmp_path / name).read_text(encoding="utf-8") == "keep\n"


def test_old_plain_file_is_compressed_and_removed_on_a_later_day(tmp_path) -> None:
    (tmp_path / "audit-2020-01-01.jsonl").write_text("old\n", encoding="utf-8")
    clock = Clock("2026-03-07")
    _handler(tmp_path, clock, retention=30)
    assert _names(tmp_path) == ["audit-2020-01-01.jsonl.gz"]
    clock.set("2026-03-08")
    handler = _handler(tmp_path, clock, retention=30)
    handler.handle(_record("x"))
    assert _names(tmp_path) == ["audit-2026-03-08.jsonl"]


def test_unreadable_plain_file_keeps_going_and_leaves_no_temp(tmp_path, capsys) -> None:
    (tmp_path / "audit-2026-03-01.jsonl").mkdir()
    (tmp_path / "audit-2026-03-02.jsonl").write_text("two\n", encoding="utf-8")
    _handler(tmp_path, Clock("2026-03-05"))
    assert _gz(tmp_path / "audit-2026-03-02.jsonl.gz") == "two\n"
    assert not [name for name in _names(tmp_path) if name.endswith(".tmp")]
    assert "审计文件" in capsys.readouterr().err


@pytest.mark.skipif(sys.platform == "win32", reason="权限位只在 POSIX 上有意义")
def test_directory_and_file_modes(tmp_path) -> None:
    previous = os.umask(0)
    try:
        folder = tmp_path / "a" / "b"
        handler = _handler(folder, Clock("2026-03-05"))
        handler.handle(_record("x"))
        clock_next = Clock("2026-03-06")
        _handler(folder, clock_next)
    finally:
        os.umask(previous)
    assert (folder.stat().st_mode & 0o777) == 0o750
    assert ((folder / "audit-2026-03-05.jsonl.gz").stat().st_mode & 0o777) == 0o640


def test_plain_file_of_an_already_compressed_day_is_appended_not_overwritten(tmp_path) -> None:
    with gzip.open(tmp_path / "audit-2026-03-05.jsonl.gz", "wt", encoding="utf-8") as handle:
        handle.write("first\n")
    (tmp_path / "audit-2026-03-05.jsonl").write_text("again\n", encoding="utf-8")
    _handler(tmp_path, Clock("2026-03-06"))
    assert _names(tmp_path) == ["audit-2026-03-05.jsonl.gz"]
    assert _gz(tmp_path / "audit-2026-03-05.jsonl.gz") == "first\nagain\n"


def test_directory_is_recreated_when_it_disappears(tmp_path) -> None:
    folder = tmp_path / "audit"
    handler = _handler(folder, Clock("2026-03-05"))
    folder.rmdir()
    handler.handle(_record("x"))
    assert (folder / "audit-2026-03-05.jsonl").read_text(encoding="utf-8") == "x\n"


def test_write_failure_never_raises_and_reports_once_a_minute(tmp_path, capsys, monkeypatch) -> None:
    blocker = tmp_path / "file"
    blocker.write_text("not a directory", encoding="utf-8")
    ticks = [1000.0]
    monkeypatch.setattr(calllog_files, "time", SimpleNamespace(monotonic=lambda: ticks[0]))
    handler = _handler(blocker / "audit", Clock("2026-03-05"))
    for _ in range(5):
        handler.handle(_record("x"))
    first = capsys.readouterr().err
    assert first.count("审计文件写入或整理失败") == 1
    ticks[0] += 61
    handler.handle(_record("x"))
    assert capsys.readouterr().err.count("审计文件写入或整理失败") == 1


def test_failure_report_survives_a_broken_stderr(tmp_path, monkeypatch) -> None:
    class Broken:
        def write(self, _text: str) -> int:
            raise OSError("closed")

        def flush(self) -> None:
            raise OSError("closed")

    blocker = tmp_path / "file"
    blocker.write_text("x", encoding="utf-8")
    monkeypatch.setattr(calllog_files, "sys", SimpleNamespace(stderr=Broken()))
    handler = _handler(blocker / "audit", Clock("2026-03-05"))
    handler.handle(_record("x"))


def test_default_clock_uses_the_configured_zone(tmp_path) -> None:
    handler = DailyFileHandler(str(tmp_path), 400, ZONE)
    assert handler._now().utcoffset() == timedelta(hours=8)


def test_concurrent_writers_keep_every_line_whole(tmp_path) -> None:
    handler = _handler(tmp_path, Clock("2026-03-05"))
    line = json.dumps({"endpoint": "/x", "pad": "文本A" * 200}, ensure_ascii=False)

    def work() -> None:
        for _ in range(50):
            handler.handle(_record(line))

    threads = [threading.Thread(target=work) for _ in range(8)]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join()
    lines = (tmp_path / "audit-2026-03-05.jsonl").read_text(encoding="utf-8").splitlines()
    assert len(lines) == 400
    assert all(json.loads(item)["endpoint"] == "/x" for item in lines)


def test_configure_audit_writes_to_both_stdout_and_the_directory(tmp_path, capsys) -> None:
    try:
        configure_audit("stdout", str(tmp_path / "audit"), 400, ZONE)
        logging.getLogger("u8co.audit").info('{"endpoint":"/healthz"}')
        out = capsys.readouterr().out
    finally:
        configure_audit("stdout")
    assert out == '{"endpoint":"/healthz"}\n'
    files = list((tmp_path / "audit").glob("audit-*.jsonl"))
    assert len(files) == 1
    assert files[0].read_text(encoding="utf-8") == '{"endpoint":"/healthz"}\n'


def test_audit_log_off_does_not_disable_the_directory(tmp_path, capsys) -> None:
    try:
        configure_audit("off", str(tmp_path / "audit"), 400, ZONE)
        logging.getLogger("u8co.audit").info("line")
    finally:
        configure_audit("stdout")
    assert capsys.readouterr().out == ""
    (path,) = (tmp_path / "audit").glob("audit-*.jsonl")
    assert path.read_text(encoding="utf-8") == "line\n"


def test_no_directory_means_no_files(tmp_path) -> None:
    try:
        configure_audit("off")
        logging.getLogger("u8co.audit").info("line")
    finally:
        configure_audit("stdout")
    assert list(tmp_path.iterdir()) == []


@pytest.fixture
def env(monkeypatch: pytest.MonkeyPatch, tmp_path):
    for name in list(os.environ):
        if name.startswith("U8CO_"):
            monkeypatch.delenv(name)
    trust = tmp_path / "trust.json"
    trust.write_text("[]", encoding="utf-8")
    monkeypatch.setenv("U8CO_TRUST_FILE", str(trust))
    return monkeypatch.setenv


def test_settings_defaults_to_no_directory_and_180_days(env) -> None:
    loaded = load_settings()
    assert loaded.audit_dir == ""
    assert loaded.audit_retention_days == 180


def test_settings_read_directory_and_retention(env) -> None:
    env("U8CO_AUDIT_DIR", "/data/auditlog")
    env("U8CO_AUDIT_RETENTION_DAYS", "3660")
    loaded = load_settings()
    assert loaded.audit_dir == "/data/auditlog"
    assert loaded.audit_retention_days == 3660


def test_relative_directory_stops_the_process(env) -> None:
    env("U8CO_AUDIT_DIR", "audit")
    with pytest.raises(SystemExit, match="U8CO_AUDIT_DIR 必须是绝对路径"):
        load_settings()
    with pytest.raises(SystemExit, match="U8CO_AUDIT_DIR"):
        parse_audit_dir("./auditlog")
    assert parse_audit_dir("") == ""


@pytest.mark.parametrize("raw", ["0", "-1", "3661", "abc", "1.5", "30 days"])
def test_bad_retention_stops_the_process(env, raw: str) -> None:
    env("U8CO_AUDIT_RETENTION_DAYS", raw)
    with pytest.raises(SystemExit, match="U8CO_AUDIT_RETENTION_DAYS 必须是 1 到 3660 的整数"):
        load_settings()


def test_retention_bounds_are_inclusive() -> None:
    assert parse_retention("") == 180
    assert parse_retention("1") == 1
    assert parse_retention("3660") == 3660
