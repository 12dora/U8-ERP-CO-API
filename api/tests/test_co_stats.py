"""调用统计的计算和存储：分档与百分位、落库累加、写不进去时的降级与上限、过期清理、表结构、候选清单。"""

from __future__ import annotations

import os
import sqlite3
from contextlib import closing
from datetime import datetime, timedelta, timezone
from pathlib import Path
from types import SimpleNamespace

import pytest
from u8co_api.co_stats import StatsRecorder, build_recorder, short_error
from u8co_api.co_stats_bucket import HIST_COLUMNS, KEY_COLUMNS, SUM_COLUMNS, Bucket, Sample, percentile, slot_of
from u8co_api.co_stats_capture import UAP_RUN, caller_of, note_request, sample_of
from u8co_api.co_stats_config import StatsConfig, load_stats_config
from u8co_api.co_stats_query import candidates, hour_range, usage
from u8co_api.co_stats_store import StatsStore
from u8co_api.errors import ApiError

_NOW = datetime(2026, 9, 27, 10, 30, tzinfo=timezone.utc)
_LOAD = "co:vouchers/load"


class _Clock:
    def __init__(self, now: datetime = _NOW) -> None:
        self.now = now

    def __call__(self) -> datetime:
        return self.now


def _recorder(path: Path, clock: _Clock | None = None, **extra) -> StatsRecorder:
    return StatsRecorder(StatsConfig(db=str(path)), clock=clock or _Clock(), **extra)


def _sample(took: int = 20, status: int = 200, **extra) -> Sample:
    return Sample(**{"endpoint": _LOAD, "status": status, "took_ms": took, **extra})


def _rows(path: Path, columns: str = "*") -> list[tuple]:
    with closing(sqlite3.connect(path)) as conn:
        return conn.execute(f"SELECT {columns} FROM usage_hourly ORDER BY hour_utc, endpoint").fetchall()


def test_latency_slots_use_inclusive_upper_bounds() -> None:
    found = [slot_of(value) for value in (0, 10, 11, 25, 2000, 2001, 30000, 30001)]
    assert found == [0, 0, 1, 1, 7, 8, 10, 11]
    assert len(HIST_COLUMNS) == 12


def test_percentiles_are_bucket_upper_bounds() -> None:
    bucket = Bucket()
    assert percentile(bucket, 50) is None
    for took, times in ((20, 90), (400, 9), (45000, 1)):
        for _ in range(times):
            bucket.add(_sample(took))
    assert [percentile(bucket, value) for value in (50, 90, 95, 99, 100)] == [25, 25, 500, 500, 45000]


def test_bucket_counts_errors_rows_bytes_cache_and_timing() -> None:
    bucket = Bucket()
    bucket.add(_sample(30, rows=5, size=100, cache_hit=True, timing=(1, 20, 3)))
    bucket.add(_sample(50, 404, size=10))
    other = Bucket()
    other.add(_sample(9000, 503, timing=(3, 40, 5)))
    bucket.merge(other)
    assert (bucket.count, bucket.err_4xx, bucket.err_5xx, bucket.max_ms, bucket.sum_ms) == (3, 1, 1, 9000, 9080)
    assert (bucket.rows_sum, bucket.bytes_sum, bucket.cache_hits, bucket.timed) == (5, 110, 1, 2)
    assert (bucket.bridge_login_wait_ms_sum, bucket.bridge_getsql_ms_sum, bucket.bridge_read_ms_sum) == (4, 60, 8)
    assert sum(bucket.hist) == 3


def test_flush_upserts_into_one_hourly_row(tmp_path: Path) -> None:
    path = tmp_path / "stats.db"
    recorder = _recorder(path)
    recorder.record(_sample(20, rows=2))
    recorder.record(_sample(700, rows=1))
    assert recorder.flush() is True
    recorder.record(_sample(40, 500))
    assert recorder.flush() is True
    columns = "hour_utc, count, err_5xx, sum_ms, max_ms, rows_sum, lat_25, lat_50, lat_1000"
    assert _rows(path, columns) == [("2026-09-27T10", 3, 1, 760, 700, 3, 1, 1, 1)]
    with closing(sqlite3.connect(path)) as conn:
        assert conn.execute("PRAGMA journal_mode").fetchone()[0] == "wal"
    health = recorder.health()
    assert health == {
        "state": "ok",
        "last_flush": "2026-09-27T10:30:00Z",
        "last_error": None,
        "pending_keys": 0,
        "dropped": 0,
    }


def test_keys_separate_hour_report_caller_and_account(tmp_path: Path) -> None:
    path, clock = tmp_path / "stats.db", _Clock()
    recorder = _recorder(path, clock)
    recorder.record(_sample())
    recorder.record(_sample(report="SA[__]示例"))
    recorder.record(_sample(caller="tool"))
    recorder.record(_sample(account="801"))
    clock.now += timedelta(hours=1)
    recorder.record(_sample())
    assert recorder.health()["pending_keys"] == 5
    recorder.flush()
    assert len(_rows(path)) == 5


def test_table_holds_only_keys_counts_and_timings(tmp_path: Path) -> None:
    path = tmp_path / "stats.db"
    _recorder(path).flush()
    with closing(sqlite3.connect(path)) as conn:
        found = {row[1]: row[2] for row in conn.execute("PRAGMA table_info(usage_hourly)")}
    assert KEY_COLUMNS == ("hour_utc", "endpoint", "report", "caller", "account")
    assert set(found) == set(KEY_COLUMNS) | set(SUM_COLUMNS) | {"max_ms"} | set(HIST_COLUMNS)
    assert {name for name, kind in found.items() if kind == "TEXT"} == set(KEY_COLUMNS)


def test_unwritable_database_degrades_and_retries(tmp_path: Path) -> None:
    blocker = tmp_path / "data"
    blocker.write_text("", encoding="utf-8")
    recorder = _recorder(blocker / "stats.db")
    recorder.record(_sample())
    assert recorder.flush() is False
    recorder.record(_sample())
    health = recorder.health()
    assert (health["state"], health["last_flush"], health["pending_keys"], health["dropped"]) == (
        "degraded",
        None,
        1,
        0,
    )
    assert health["last_error"] and str(tmp_path) not in health["last_error"]
    blocker.unlink()
    blocker.mkdir()
    assert recorder.flush() is True
    assert recorder.health()["state"] == "ok" and recorder.health()["last_error"] is None
    assert _rows(blocker / "stats.db", "count") == [(2,)]


def test_pending_keys_are_capped_and_drops_counted(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    recorder = _recorder(tmp_path / "stats.db", max_keys=2)
    for name in ("co:a", "co:b", "co:c", "co:a"):
        recorder.record(_sample(endpoint=name))
    assert (recorder.health()["pending_keys"], recorder.health()["dropped"]) == (2, 1)

    def fail(_batch) -> None:
        # 落库期间新键又占满内存：放不回去的旧数据按调用次数计入 dropped。
        recorder.record(_sample(endpoint="co:d"))
        recorder.record(_sample(endpoint="co:e"))
        raise sqlite3.OperationalError("database is locked")

    monkeypatch.setattr(recorder.store, "write", fail)
    assert recorder.flush() is False
    assert (recorder.health()["pending_keys"], recorder.health()["dropped"]) == (2, 4)


def test_old_buckets_are_pruned_once_a_day(tmp_path: Path) -> None:
    path, clock = tmp_path / "stats.db", _Clock(datetime(2025, 1, 1, tzinfo=timezone.utc))
    recorder = _recorder(path, clock)
    recorder.record(_sample())
    recorder.flush()
    clock.now = _NOW
    recorder.record(_sample())
    recorder.flush()
    assert _rows(path, "hour_utc") == [("2026-09-27T10",)]
    # 一天内不重复清理。
    clock.now = datetime(2025, 1, 1, tzinfo=timezone.utc)
    recorder.record(_sample())
    clock.now = _NOW + timedelta(hours=1)
    recorder.flush()
    assert len(_rows(path)) == 2
    clock.now = _NOW + timedelta(hours=25)
    recorder.flush()
    assert _rows(path, "hour_utc") == [("2026-09-27T10",)]


def test_start_and_stop_flush(tmp_path: Path) -> None:
    path = tmp_path / "stats.db"
    recorder = _recorder(path)
    recorder.start()
    recorder.record(_sample())
    recorder.stop()
    assert _rows(path, "count") == [(1,)]


def test_disabled_recorder_does_nothing() -> None:
    for recorder in (build_recorder(None), build_recorder(StatsConfig())):
        recorder.start()
        recorder.record(_sample())
        recorder.stop()
        assert recorder.flush() is False
        assert recorder.health()["state"] == "disabled" and recorder.health()["pending_keys"] == 0


def test_error_text_carries_no_path() -> None:
    denied = PermissionError(13, "Permission denied", "/data/stats.db")
    assert short_error(denied) == "PermissionError: Permission denied"
    assert "/data" not in short_error(sqlite3.OperationalError("cannot open /data/stats.db"))
    assert short_error(RuntimeError("/data/secret")) == "RuntimeError"


def test_config_from_environment(tmp_path: Path) -> None:
    assert load_stats_config({}) == StatsConfig("", 30, 400)
    assert load_stats_config({"U8CO_STATS_DB": "OFF"}).db == ""
    path = str(tmp_path / "stats.db")
    env = {"U8CO_STATS_DB": path, "U8CO_STATS_FLUSH_SECONDS": "5", "U8CO_STATS_RETENTION_DAYS": "30"}
    assert load_stats_config(env) == StatsConfig(path, 5, 30)
    for bad in ({"U8CO_STATS_DB": "stats.db"}, {"U8CO_STATS_FLUSH_SECONDS": "0"}, {"U8CO_STATS_RETENTION_DAYS": "x"}):
        with pytest.raises(SystemExit):
            load_stats_config(bad)


def test_caller_keeps_no_personal_identifier() -> None:
    def state(client: str, sub: str | None) -> SimpleNamespace:
        return SimpleNamespace(trust_name="tool", caller_id=client, token_sub=sub)

    assert caller_of(state("app-1", "user-a")) == "tool/app-1"
    assert caller_of(state("app-1", None)) == "tool/app-1"
    assert caller_of(state("user-a", "user-a")) == "tool"
    assert caller_of(state("unknown", None)) == "tool"
    assert caller_of(SimpleNamespace()) == ""


def test_only_uap_ids_are_noted_before_the_bridge_call() -> None:
    def noted(report: str) -> str | None:
        request = SimpleNamespace(state=SimpleNamespace())
        note_request(request, UAP_RUN, SimpleNamespace(report=report))
        return getattr(request.state, "stats_report", None)

    guid = "00000000-0000-4000-8000-00000000000a"
    for found in ("SA[__]示例", guid, guid.upper()):
        assert noted(found) == found
    others = ("SA040405_01", "示例报表", guid[:-1], guid + "0", guid + "\n", f"{{{guid}}}", guid.replace("-", ""))
    for other in others:
        assert noted(other) is None, other


def test_endpoint_is_the_route_template() -> None:
    scope = {"route": SimpleNamespace(path="/v1/co/vouchers/{id}"), "path_params": {"id": 987654}}
    request = SimpleNamespace(scope=scope, state=SimpleNamespace())
    assert sample_of(request, 200, 5, 0).endpoint == "co:vouchers/{id}"


def test_hour_range_defaults_and_rejects() -> None:
    assert hour_range(None, None, _NOW) == ("2026-09-21T00", "2026-09-27T10")
    assert hour_range("2026-09-01", "2026-09-02", _NOW) == ("2026-09-01T00", "2026-09-02T23")
    assert hour_range("2026-09-01T08", "2026-09-01T09", _NOW) == ("2026-09-01T08", "2026-09-01T09")
    for start, end in (("2026-09-31", None), ("yesterday", None), ("2026-09-02", "2026-09-01")):
        with pytest.raises(ApiError) as caught:
            hour_range(start, end, _NOW)
        assert caught.value.status == 400


def test_usage_merges_hours_and_groups(tmp_path: Path) -> None:
    clock = _Clock()
    recorder = _recorder(tmp_path / "stats.db", clock)
    recorder.record(_sample(20, report="SA[__]示例", account="801"))
    clock.now += timedelta(hours=2)
    recorder.record(_sample(60, report="SA[__]示例", account="802"))
    recorder.record(_sample(80, 500, endpoint="co:health"))
    recorder.flush()
    hours = ("2026-09-27T00", "2026-09-27T23")
    found = usage(recorder.store, hours, "endpoint", {})
    first = found["items"][0]
    shown = tuple(first[name] for name in ("key", "count", "avg_ms", "max_ms", "p99_ms"))
    assert shown == (_LOAD, 2, 40.0, 60, 100)
    assert (found["total"]["count"], found["total"]["errors_5xx"], found["total"]["bridge_timing"]) == (3, 1, None)
    assert [item["key"] for item in usage(recorder.store, hours, "report", {})["items"]] == ["SA[__]示例"]
    assert [item["key"] for item in usage(recorder.store, hours, "account", {})["items"]] == [None, "801", "802"]
    only = usage(recorder.store, hours, "account", {"endpoint": _LOAD, "report": "SA[__]示例"})
    assert only["total"]["count"] == 2
    empty = usage(recorder.store, ("2026-01-01T00", "2026-01-01T23"), "caller", {})
    assert empty["items"] == [] and empty["total"]["count"] == 0 and empty["total"]["p95_ms"] is None


def test_candidates_by_daily_calls_or_p95(tmp_path: Path) -> None:
    recorder = _recorder(tmp_path / "stats.db")
    for _ in range(601):
        recorder.record(_sample(100, endpoint=UAP_RUN, report="SA[__]常用"))
    for report, took in (("IA[__]慢", 3000), ("IA[__]临界", 2000), ("GL[__]少用", 100)):
        recorder.record(_sample(took, endpoint=UAP_RUN, report=report))
    recorder.record(_sample(9000, endpoint=_LOAD, report="CA[__]别的接口"))
    recorder.flush()
    found = candidates(recorder.store, _NOW, (30, 20.0, 2000))
    assert [(item["report"], item["reasons"]) for item in found["items"]] == [
        ("SA[__]常用", ["daily_calls"]),
        ("IA[__]慢", ["p95"]),
    ]
    assert found["items"][0]["daily_calls"] == 20.03
    assert (found["from"], found["to"]) == ("2026-08-28T11", "2026-09-27T10")


def test_candidates_window_is_exactly_days_of_hours(tmp_path: Path) -> None:
    clock = _Clock(datetime(2026, 9, 26, 10, tzinfo=timezone.utc))
    recorder = _recorder(tmp_path / "stats.db", clock)
    run = {"endpoint": UAP_RUN, "report": "SA[__]常用"}
    recorder.record(_sample(**run))
    clock.now += timedelta(hours=1)
    for _ in range(20):
        recorder.record(_sample(**run))
    recorder.flush()
    found = candidates(recorder.store, _NOW, (1, 20.0, 100000))
    assert (found["from"], found["to"], found["items"]) == ("2026-09-26T11", "2026-09-27T10", [])
    recorder.record(_sample(**run))
    recorder.flush()
    (item,) = candidates(recorder.store, _NOW, (1, 20.0, 100000))["items"]
    assert (item["count"], item["daily_calls"]) == (21, 21.0)


def test_queries_leave_the_database_as_it_is(tmp_path: Path) -> None:
    # Windows 的路径不能有问号。
    folder = tmp_path / ("a b#%" if os.name == "nt" else "a b?#%")
    folder.mkdir()
    path = folder / "stats.db"
    recorder = _recorder(path)
    recorder.record(_sample())
    recorder.flush()
    # 回滚日志模式的库（例如备份恢复出来的）：查询照样读，不切换日志模式。
    with closing(sqlite3.connect(path)) as conn:
        conn.execute("PRAGMA journal_mode=DELETE")
    found = usage(recorder.store, ("2026-09-27T00", "2026-09-27T23"), "endpoint", {})
    assert found["total"]["count"] == 1
    with closing(sqlite3.connect(path)) as conn:
        assert conn.execute("PRAGMA journal_mode").fetchone()[0] == "delete"


def test_queries_never_create_the_database(tmp_path: Path) -> None:
    path = tmp_path / "stats.db"
    with pytest.raises(sqlite3.OperationalError):
        StatsStore(str(path)).aggregate("endpoint", ("2026-09-27T00", "2026-09-27T23"), {})
    assert not path.exists()
