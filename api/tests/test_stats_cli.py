"""u8co-api stats 和 keys list 的 last_used_at：真实应用记下的统计与审计，再由命令读出。"""

from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path

import pytest
from tests.key_support import ID_A, ID_B, SECRET_B, bearer, key_client, key_row, token, write_keys_file
from tests.test_co_gate import FakeBridge, _login
from u8co_api import cli, stats_cli
from u8co_api.co_stats_bucket import Bucket
from u8co_api.co_stats_config import StatsConfig
from u8co_api.co_stats_store import StatsStore

_HEX = "ab" * 32
ID_C = "00000000000000c3"
_ENV = ("U8CO_STATS_DB", "U8CO_AUDIT_DIR", "U8CO_KEYS_FILE", "U8CO_TRUST_FILE", "U8CO_OIDC_ISSUER")


@pytest.fixture
def site(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> Path:
    for name in _ENV:
        monkeypatch.delenv(name, raising=False)
    # app-a 可写，app-b 只读，app-c 从不调用；都只开放账套 803。
    rows = (
        key_row(write=True, accounts=["803"]),
        key_row(ID_B, SECRET_B, name="app-b", accounts=["803"]),
        key_row(ID_C, name="app-c"),
    )
    monkeypatch.setenv("U8CO_KEYS_FILE", write_keys_file(tmp_path / "keys.json", *rows))
    monkeypatch.setenv("U8CO_STATS_DB", str(tmp_path / "stats.db"))
    monkeypatch.setenv("U8CO_AUDIT_DIR", str(tmp_path / "audit"))
    return tmp_path


def _traffic(root: Path) -> None:
    """app-a：一次读、一次账套不允许的写；app-b（只读）：一次写被拒；一次无效密钥。"""
    client = key_client(
        str(root / "keys.json"),
        accounts=("803",),
        enabled=True,
        bridge_url="http://127.0.0.1:9/u8co",
        bridge_secret=_HEX,
        stats=StatsConfig(db=str(root / "stats.db")),
        audit_dir=str(root / "audit"),
    )
    write = {"type": "sale_order", "id": 1234567, "action": "verify"}
    with client:
        client.app.state.co_bridge = FakeBridge()
        read = client.post("/v1/co/login-check", json=_login(), headers=bearer(token()))
        denied = client.post("/v1/co/vouchers/verify", json=_login(acc="802", **write), headers=bearer(token()))
        reader = bearer(token(ID_B, SECRET_B))
        refused = client.post("/v1/co/vouchers/verify", json=_login(**write), headers=reader)
        unknown = client.get("/v1/co/health", headers=bearer(token("00000000000000ff")))
    statuses = (read.status_code, denied.status_code, refused.status_code, unknown.status_code)
    assert statuses == (200, 403, 403, 401), denied.text


def _run(capsys, *args: str, code: int = 0) -> dict:
    capsys.readouterr()
    assert cli.main([*args, "--json"]) == code
    out = capsys.readouterr().out
    assert out.isascii() and out.count("\n") == 1
    return json.loads(out)


def test_callers_and_usage(site: Path, capsys) -> None:
    _traffic(site)
    found = {row["name"]: row for row in _run(capsys, "stats", "callers")["callers"]}
    one = found["app-a"]
    assert (one["kind"], one["calls"], one["writes"], one["failures"], one["accounts"]) == ("key", 2, 1, 1, ["802", "803"])
    assert [key["id"] for key in one["keys"]] == [ID_A] and one["keys"][0]["last_used_at"] == one["last_call_at"]
    titles = {item["endpoint"]: item["title"] for item in one["operations"]}
    assert set(titles) == {"co:login-check", "co:vouchers/verify"}
    assert all(title and not title.startswith("co:") for title in titles.values())
    assert (found["app-b"]["writes"], found["app-b"]["failures"]) == (1, 1) and "app-c" not in found
    assert found[None]["kind"] == "other" and "keys" not in found[None]
    usage = _run(capsys, "stats", "usage", "--caller", "app-a", "--days", "1")
    assert usage["total"] == {"calls": 2, "writes": 1, "failures": 1} and usage["caller"] == "app-a"
    assert {row["endpoint"]: row["write"] for row in usage["operations"]} == {
        "co:login-check": False,
        "co:vouchers/verify": True,
    }


def test_recent_shows_failures_without_business_data(site: Path, capsys) -> None:
    _traffic(site)
    found = _run(capsys, "stats", "recent")
    assert found["truncated"] is False
    unknown, refused, denied = found["failures"]
    assert (unknown["status"], unknown["caller"], unknown["auth_reason"]) == (401, None, "unknown_key")
    assert (denied["status"], denied["caller"], denied["operators"]) == (403, "app-a", ["802=op001"])
    # 在读写权限上被拒的请求审计里没有动作，接口按请求路径认出。
    for row in (refused, denied):
        assert row["endpoint"] == "co:vouchers/verify" and row["title"] and row["message"]
    assert "1234567" not in json.dumps(found)
    limited = _run(capsys, "stats", "recent", "--limit", "1")
    assert [row["status"] for row in limited["failures"]] == [401] and limited["truncated"] is True
    mine = _run(capsys, "stats", "recent", "--caller", "app-b")
    assert [row["status"] for row in mine["failures"]] == [403] and mine["truncated"] is False


def test_recent_gives_the_response_error_code(site: Path, capsys, monkeypatch) -> None:
    _traffic(site)
    codes = [row["code"] for row in _run(capsys, "stats", "recent")["failures"]]
    assert codes == ["unauthorized", "forbidden", "account_not_allowed"]
    # 统计库配置写错不影响 recent。
    monkeypatch.setenv("U8CO_STATS_DB", "relative.db")
    assert len(_run(capsys, "stats", "recent")["failures"]) == 3
    assert _run(capsys, "stats", "callers", code=1)["error"]["code"] == "stats_not_configured"


def test_recent_reads_older_audit_lines(site: Path, capsys) -> None:
    now = datetime.now(timezone.utc).isoformat()
    lines = [{"ts": now, "status": 403, "outcome": "account_read_only"}, {"ts": now, "status": 403, "outcome": "denied"}]
    folder = site / "audit"
    folder.mkdir()
    name = f"audit-{datetime.now().date().isoformat()}.jsonl"
    (folder / name).write_text("".join(json.dumps(line) + "\n" for line in lines), encoding="utf-8")
    codes = [row["code"] for row in _run(capsys, "stats", "recent")["failures"]]
    assert codes == ["forbidden", "account_read_only"]


def test_keys_list_adds_last_used_only_with_statistics(site: Path, capsys, monkeypatch) -> None:
    _traffic(site)
    keys = {key["name"]: key for key in _run(capsys, "keys", "list")["keys"]}
    assert keys["app-a"]["last_used_at"].endswith(":00:00Z") and keys["app-c"]["last_used_at"] is None
    monkeypatch.setenv("U8CO_STATS_DB", "off")
    assert all("last_used_at" not in key for key in _run(capsys, "keys", "list")["keys"])


def test_days_limit_the_window(site: Path, capsys, monkeypatch) -> None:
    bucket = Bucket(count=3)
    StatsStore(str(site / "stats.db")).write({("2026-01-01T05", "co:health", "", f"app-a/{ID_A}", ""): bucket})
    monkeypatch.setattr(stats_cli, "utc_now", lambda: datetime(2026, 1, 3, 5, tzinfo=timezone.utc))
    assert _run(capsys, "stats", "callers", "--days", "2")["callers"] == []
    assert [row["calls"] for row in _run(capsys, "stats", "callers", "--days", "3")["callers"]] == [3]


def test_disabled_and_missing(site: Path, capsys, monkeypatch) -> None:
    empty = _run(capsys, "stats", "callers")
    assert empty["callers"] == [] and not (site / "stats.db").exists()
    monkeypatch.delenv("U8CO_STATS_DB")
    off = _run(capsys, "stats", "usage", code=1)
    assert off["error"]["code"] == "stats_not_configured" and "U8CO_STATS_DB" in off["error"]["message"]
    monkeypatch.delenv("U8CO_AUDIT_DIR")
    assert _run(capsys, "stats", "recent", code=1)["error"]["code"] == "audit_not_configured"
    assert _run(capsys, "stats", "callers", "--days", "0", code=2)["error"]["code"] == "usage"


def test_text_output(site: Path, capsys) -> None:
    _traffic(site)
    for command in ("callers", "usage", "recent"):
        capsys.readouterr()
        assert cli.main(["stats", command]) == 0
        assert "app-a" in capsys.readouterr().out or command == "usage"
