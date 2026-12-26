"""健康检查、状态报告和命令行入口。离线：不连桥、不连 Redis。"""

from __future__ import annotations

import json
import os
import re
import sqlite3
import subprocess
import sys
import threading
import time
from contextlib import closing
from datetime import UTC, datetime, timedelta
from pathlib import Path

import pytest
from u8co_events import config, health, main, publisher
from u8co_events.diff import Scope
from u8co_events.outbox import OutboxLoop
from u8co_events.readonly import ReadOnlyState
from u8co_events.state import Store
from u8co_events.status import TypeStatus

from fakes_pub import BASE_CONF, FakeRedis, RecordingPublisher, make_config, make_event

T0 = datetime(2026, 9, 28, 1, 0, 0, tzinfo=UTC)


class Clock:
    def __init__(self) -> None:
        self.now = T0

    def __call__(self) -> datetime:
        return self.now


def _store_with_one_type(path) -> Store:
    store = Store(path)
    store.register("999", "sale_order")
    scope = Scope("999", "sale_order", "2026-09-28T01:00:00Z")
    store.commit_cycle(scope, "6000", [], [make_event(1, "5000")])
    return store


def test_report_lag_and_outbox(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    store = _store_with_one_type(cfg.state_path)
    clock = Clock()
    monitor = health.Monitor(cfg, now=clock)
    clock.now = T0 + timedelta(seconds=90)
    report = monitor.report(store)
    store.close()
    assert report["ok"] is True
    assert report["outbox_size"] == 1
    [row] = report["types"]
    assert (row["account"], row["type"], row["watermark"]) == ("999", "sale_order", "6000")
    assert row["lag_seconds"] == 90


def test_report_flags_stale_type_and_dead_thread(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    store = _store_with_one_type(cfg.state_path)
    clock = Clock()
    dead = threading.Thread(target=lambda: None)
    dead.start()
    dead.join()
    monitor = health.Monitor(
        cfg, threads={"poller": dead}, checks=[lambda: ["发布线程 1000 秒没有成功一轮"]], now=clock
    )
    clock.now = T0 + timedelta(hours=1)
    report = monitor.report(store)
    store.close()
    assert report["ok"] is False
    text = " ".join(report["problems"])
    assert "poller" in text and "发布线程" in text and "999/sale_order" in text
    assert "删除扫描" in text


def test_http_healthz_and_probe(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    _store_with_one_type(cfg.state_path).close()
    server = health.bind("127.0.0.1:0")
    health.start_server(server, health.Monitor(cfg), cfg.state_path)
    try:
        port = server.server_address[1]
        assert health.probe(f"127.0.0.1:{port}") == 0
    finally:
        health.stop_server(server)
    assert health.probe(f"127.0.0.1:{port}") == 1


def _write_private(path, text: str) -> str:
    path.write_text(text, encoding="utf-8")
    os.chmod(path, 0o600)
    return str(path)


def _config_file(tmp_path, **top) -> str:
    data = json.loads(json.dumps(BASE_CONF))
    data["state_path"] = str(tmp_path / "state" / "s.sqlite3")
    data["bridge"]["secret_file"] = _write_private(tmp_path / "secret", "ab" * 32)
    op = {"acc": "999", "year": "2026", "operator": "op001", "password": "x"}
    data["accounts"][0]["operator_file"] = _write_private(tmp_path / "op.json", json.dumps(op))
    data.update(top)
    return _write_private(tmp_path / "config.json", json.dumps(data))


def test_cli_check_with_stdout_publisher(tmp_path, capsys):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    assert main.main(["--config", path, "check"]) == main.EXIT_OK
    assert "配置检查通过" in capsys.readouterr().out


def test_cli_status_prints_json(tmp_path, capsys):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    _store_with_one_type(tmp_path / "state" / "s.sqlite3").close()
    assert main.main(["--config", path, "status"]) == main.EXIT_OK
    report = json.loads(capsys.readouterr().out)
    assert report["outbox_size"] == 1
    assert report["types"][0]["type"] == "sale_order"


def test_cli_config_error_exit_code(tmp_path, capsys):
    bad = _write_private(tmp_path / "bad.json", json.dumps({"unknown_key": 1}))
    assert main.main(["--config", bad, "status"]) == main.EXIT_CONFIG
    assert "配置错误" in capsys.readouterr().err


@pytest.mark.skipif(sys.platform == "win32", reason="用权限位造放宽的文件；Windows 见 test_private_file")
def test_cli_check_refuses_loose_secret(tmp_path, capsys):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    os.chmod(tmp_path / "secret", 0o644)
    assert main.main(["--config", path, "check"]) == main.EXIT_CONFIG


def test_scan_error_and_removed_types(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    store = _store_with_one_type(cfg.state_path)
    store.record_error(Scope("999", "sale_order", "2026-09-28T01:00:00Z"), "桥超时", scan=True)
    # 配置里已经去掉的类型留下的旧行：不显示、不影响健康。
    store.register("999", "dispatch")
    store.close()
    with closing(ReadOnlyState(cfg.state_path)) as state:
        report = health.Monitor(cfg, now=Clock()).report(state)
    assert [row["type"] for row in report["types"]] == ["sale_order"]
    assert report["ok"] is False
    assert "桥超时" in report["problems"][0]


class _FakeState:
    def __init__(self, rows: list[TypeStatus]) -> None:
        self._rows = rows

    def status(self, pairs=None):
        return [st for st in self._rows if pairs is None or (st.account, st.type) in pairs]

    def outbox_size(self) -> int:
        return 0

    def outbox_kept(self) -> dict[str, int]:
        return {}

    def outbox_head(self) -> None:
        return None


def test_watermark_reset_alerts_for_a_day_and_notes_are_warnings(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    at = "2026-09-28T01:00:00Z"
    row = TypeStatus("999", "sale_order", "10", 1, at, at, at, None, None, at, "900->10")
    clock = Clock()
    monitor = health.Monitor(cfg, notes=[lambda: ["stream 超长"]], now=clock)
    report = monitor.report(_FakeState([row]))
    assert report["ok"] is False
    assert "900->10" in report["problems"][0]
    assert report["warnings"] == ["stream 超长"]
    clock.now = T0 + timedelta(hours=25)
    fresh = TypeStatus(
        "999", "sale_order", "10", 1, at, clock.now.isoformat(), clock.now.isoformat(), None, None, at, "900->10"
    )
    assert health.Monitor(cfg, now=clock).report(_FakeState([fresh]))["ok"] is True


def test_watermark_reset_on_test_account_is_only_a_warning(tmp_path):
    accounts = [{"acc": "999", "operator_file": "/run/secrets/op.json", "types": ["sale_order"], "restored_by_tests": True}]
    cfg = make_config(str(tmp_path / "s.sqlite3"), accounts=accounts)
    assert cfg.accounts[0].restored_by_tests is True
    at = "2026-09-28T01:00:00Z"
    row = TypeStatus("999", "sale_order", "10", 1, at, at, at, None, None, at, "900->10")
    report = health.Monitor(cfg, now=Clock()).report(_FakeState([row]))
    assert report["ok"] is True
    assert any("900->10" in text and "测试账套" in text for text in report["warnings"])


def test_readonly_state_never_creates_db(tmp_path):
    missing = tmp_path / "nope.sqlite3"
    try:
        ReadOnlyState(missing)
    except sqlite3.Error:
        pass
    assert not missing.exists()


def test_healthz_on_missing_db_is_503_and_creates_nothing(tmp_path):
    cfg = make_config(str(tmp_path / "missing.sqlite3"))
    server = health.bind("127.0.0.1:0")
    health.start_server(server, health.Monitor(cfg), cfg.state_path)
    try:
        assert health.probe(f"127.0.0.1:{server.server_address[1]}") == 1
    finally:
        health.stop_server(server)
    assert not (tmp_path / "missing.sqlite3").exists()


def _redis_config_file(tmp_path, **top) -> str:
    return _config_file(tmp_path, redis={"url": "redis://redis:6379/0"}, **top)


def test_cli_redis_down_has_own_exit_code(tmp_path, monkeypatch, capsys):
    fake = FakeRedis()
    fake.down = True
    monkeypatch.setattr(publisher, "redis_client", lambda conf: fake)
    assert main.main(["--config", _redis_config_file(tmp_path), "check"]) == main.EXIT_REDIS_DOWN
    assert "Redis 不可用" in capsys.readouterr().err


def test_cli_refuses_reseed_when_streams_exist(tmp_path, monkeypatch, capsys):
    fake = FakeRedis()
    fake.streams["u8co:events:999"] = [("1-0", {})]
    monkeypatch.setattr(publisher, "redis_client", lambda conf: fake)
    assert main.main(["--config", _redis_config_file(tmp_path), "check"]) == main.EXIT_RESEED
    assert "--init" in capsys.readouterr().err


def test_reseed_allowed_with_init_or_when_state_exists(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"), redis={"url": "redis://redis:6379/0"})
    fake = FakeRedis()
    fake.streams["u8co:events:999"] = [("1-0", {})]
    pub = publisher.build_publisher(cfg, client=fake)
    main.guard_reseed(cfg, pub, fresh=True, init=True)
    main.guard_reseed(cfg, pub, fresh=False)


def test_fresh_state_and_no_streams_starts(tmp_path, monkeypatch):
    fake = FakeRedis()
    monkeypatch.setattr(publisher, "redis_client", lambda conf: fake)
    assert main.main(["--config", _redis_config_file(tmp_path), "check"]) == main.EXIT_OK


def test_cli_help_names_the_default_config(capsys, monkeypatch):
    monkeypatch.setenv("COLUMNS", "500")
    with pytest.raises(SystemExit):
        main.parse_args(["--help"])
    assert config.DEFAULT_CONFIG in capsys.readouterr().out


def _check_json(path: str, capsys) -> tuple[int, dict]:
    code = main.main(["--config", path, "check", "--json"])
    [line] = capsys.readouterr().out.splitlines()
    assert line.isascii()
    return code, json.loads(line)


def test_check_json(tmp_path, monkeypatch, capsys):
    good = _config_file(tmp_path, publisher={"kind": "stdout"})
    assert _check_json(good, capsys) == (main.EXIT_OK, {"ok": True, "problems": []})
    bad = _write_private(tmp_path / "bad.json", json.dumps({"unknown_key": 1}))
    code, found = _check_json(bad, capsys)
    assert (code, found["ok"], found["problems"][0]["code"]) == (main.EXIT_CONFIG, False, "config_invalid")
    assert "unknown_key" in found["problems"][0]["text"]
    fake = FakeRedis()
    monkeypatch.setattr(publisher, "redis_client", lambda conf: fake)
    fake.streams["u8co:events:999"] = [("1-0", {})]
    code, found = _check_json(_redis_config_file(tmp_path), capsys)
    assert (code, found["problems"][0]["code"]) == (main.EXIT_RESEED, "reseed_refused")
    fake.down = True
    code, found = _check_json(_redis_config_file(tmp_path), capsys)
    assert (code, found["problems"][0]["code"]) == (main.EXIT_REDIS_DOWN, "redis_unavailable")


def test_files_saved_with_a_bom_are_accepted(tmp_path, capsys):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    for name in ("config.json", "secret", "op.json"):
        target = tmp_path / name
        target.write_bytes(b"\xef\xbb\xbf" + target.read_bytes())
    assert _check_json(path, capsys)[0] == main.EXIT_OK


def test_check_reports_an_unusable_state_file(tmp_path, capsys):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    (tmp_path / "state").mkdir()
    (tmp_path / "state" / "s.sqlite3").write_bytes(b"not a database" * 100)
    code, found = _check_json(path, capsys)
    assert (code, found["problems"][0]["code"]) == (main.EXIT_FAIL, "state_unavailable")


def test_check_reports_a_folder_it_may_not_enter(tmp_path, capsys, monkeypatch):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    exists = Path.exists

    def refuse(self, **kwargs):
        if self.name == "s.sqlite3":
            raise PermissionError(13, "Permission denied")
        return exists(self, **kwargs)

    monkeypatch.setattr(Path, "exists", refuse)
    code, found = _check_json(path, capsys)
    assert (code, found["problems"][0]["code"]) == (main.EXIT_FAIL, "state_unavailable")


def test_check_leaves_the_state_alone(tmp_path, capsys):
    path = _config_file(tmp_path, publisher={"kind": "stdout"})
    state = tmp_path / "state"
    assert _check_json(path, capsys)[0] == main.EXIT_OK
    assert not state.exists()
    _store_with_one_type(state / "s.sqlite3").close()
    db = sqlite3.connect(state / "s.sqlite3")
    db.executescript("DROP TABLE entity_snap; UPDATE meta SET value = '3' WHERE key = 'schema_version';")
    db.close()
    before = {item.name: item.read_bytes() for item in state.iterdir()}
    assert _check_json(path, capsys)[0] == main.EXIT_OK
    assert {item.name: item.read_bytes() for item in state.iterdir()} == before


def test_config_that_is_not_utf8(tmp_path, capsys):
    bad = tmp_path / "bad.json"
    bad.write_bytes(b'{"push": "\xff secret-text"}')
    code, found = _check_json(str(bad), capsys)
    assert (code, found["problems"][0]["code"]) == (main.EXIT_CONFIG, "config_invalid")
    assert "UTF-8" in found["problems"][0]["text"] and "secret-text" not in found["problems"][0]["text"]


def test_a_taken_port_stops_the_start_before_any_work(tmp_path, monkeypatch, capsys):
    monkeypatch.setattr(main.Runner, "start", lambda self: pytest.fail("不该开始"))
    server = health.bind("127.0.0.1:0")
    try:
        listen = f"127.0.0.1:{server.server_address[1]}"
        path = _config_file(tmp_path, publisher={"kind": "stdout"}, health={"listen": listen})
        assert main.main(["--config", path, "run"]) == main.EXIT_FAIL
    finally:
        health.stop_server(server)
    assert listen in capsys.readouterr().err
    assert not (tmp_path / "state").exists()


def _head_report(tmp_path, loop=None) -> dict:
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    with closing(ReadOnlyState(cfg.state_path, cfg.codes())) as state:
        return health.Monitor(cfg, now=Clock()).report(state, loop)


def test_report_names_the_first_waiting_event(tmp_path):
    store = _store_with_one_type(tmp_path / "s.sqlite3")
    head = _head_report(tmp_path)["outbox_head"]
    assert (head["account"], head["type"], head["id"], head["kind"]) == ("999", "sale_order", 1, "modified")
    assert head["code"] == json.loads(store.pending_outbox(1)[0].payload)["code"]
    assert (head["created_at"], head["failures"], head["error"]) == ("2026-09-28T01:00:00Z", 0, None)
    pub = RecordingPublisher()
    pub.fail_next = True
    loop = OutboxLoop(store, pub, 10, 0.0)
    with pytest.raises(RuntimeError):
        loop.drain_once()
    loop.last_error = "PublishError: 401"
    head = _head_report(tmp_path, loop)["outbox_head"]
    assert (head["failures"], head["error"]) == (1, "PublishError: 401")
    loop.drain_once()
    assert _head_report(tmp_path, loop)["outbox_head"] is None
    store.close()


def test_events_of_removed_accounts_stay_and_are_named(tmp_path):
    path = tmp_path / "s.sqlite3"
    removed = Scope("998", "sale_order", "2026-09-28T01:00:00Z")
    with closing(Store(path)) as store:
        store.commit_cycle(removed, "1", [], [make_event(7, "1", acc="998")])
    with closing(_store_with_one_type(path)):
        pass
    report = _head_report(tmp_path)
    assert (report["ok"], report["outbox_size"], report["outbox_head"]["account"]) == (True, 1, "999")
    assert len(report["warnings"]) == 1 and "998" in report["warnings"][0] and "1 个事件" in report["warnings"][0]
    pub = RecordingPublisher()
    with closing(Store(path, {"999"})) as store:
        assert OutboxLoop(store, pub, 10, 0.0).drain_all() == 1
    # 账套加回后接着发。
    with closing(Store(path, {"998", "999"})) as store:
        assert OutboxLoop(store, pub, 10, 0.0).drain_all() == 1
    assert len(pub.sent) == 2


def test_probe_prints_the_reply_and_ignores_proxies(tmp_path, monkeypatch, capsys):
    monkeypatch.setenv("http_proxy", "http://127.0.0.1:9")
    monkeypatch.delenv("no_proxy", raising=False)
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    server = health.bind("127.0.0.1:0")
    health.start_server(server, health.Monitor(cfg), cfg.state_path)
    try:
        listen = f"127.0.0.1:{server.server_address[1]}"
        assert health.probe(listen) == 1
        assert json.loads(capsys.readouterr().out)["ok"] is False
        _store_with_one_type(cfg.state_path).close()
        assert health.probe(listen) == 0
        assert json.loads(capsys.readouterr().out)["ok"] is True
    finally:
        health.stop_server(server)


class _StuckThread:
    def __init__(self) -> None:
        self.limits: list[float] = []

    def is_alive(self) -> bool:
        return True

    def join(self, limit: float) -> None:
        self.limits.append(limit)
        time.sleep(0.05)


class _NoPublisher:
    def close(self) -> None:
        pass


def test_all_threads_share_one_stop_limit(tmp_path):
    cfg = make_config(str(tmp_path / "s.sqlite3"))
    runner = main.Runner(cfg, None, _NoPublisher())
    threads = {"outbox": _StuckThread(), "poller": _StuckThread()}
    runner.threads = threads
    runner.stop.set()
    assert runner.wait() == main.EXIT_OK
    [first], [second] = threads["outbox"].limits, threads["poller"].limits
    limit = cfg.bridge.timeout_seconds + main.STOP_MARGIN
    assert first == pytest.approx(limit, abs=1) and second < first


def test_windows_host_uses_the_same_stop_limit():
    """宿主程序按配置算停机时限，缺省值与这里相同。"""
    source = (Path(__file__).resolve().parents[2] / "api/windows/src/ServiceSpec.cs").read_text(encoding="utf-8")
    numbers = dict(re.findall(r"const int (\w+) = (\d+);", source))
    data = json.loads(json.dumps(BASE_CONF))
    data["bridge"].pop("timeout_seconds", None)
    data["publisher"] = {"kind": "http"}
    data["push"] = {"url": "http://192.0.2.10/hook", "secret_file": "/run/secrets/push"}
    cfg = config.from_dict(data, {})
    assert int(numbers["BridgeTimeoutDefault"]) == cfg.bridge.timeout_seconds
    assert int(numbers["PushTimeoutDefault"]) == cfg.push.timeout_seconds
    assert int(numbers["StopMargin"]) == main.STOP_MARGIN


def test_module_entry_is_the_same_command():
    env = dict(os.environ, PYTHONPATH=os.pathsep.join(sys.path))
    done = subprocess.run([sys.executable, "-m", "u8co_events", "--help"], env=env, capture_output=True, check=True)
    assert b"push-test" in done.stdout
