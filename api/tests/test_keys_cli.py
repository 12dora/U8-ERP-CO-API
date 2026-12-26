"""命令 u8co-api keys：各子命令、--json 的形状、文件权限、加锁，以及创建的密钥能通过校验。"""

from __future__ import annotations

import json
import os
import stat
import subprocess
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pytest
from tests.key_support import ID_A, SECRET, key_row, write_keys_file
from u8co_api import caller_keys_store, cli, file_store, keys_cli, secure_files
from u8co_api.caller_keys import KeyRefused, KeyStore
from u8co_api.caller_keys_file import KeyFileError, split_token

BASIC = ("create", "--name", "app-a", "--accounts", "801,802", "--read")


@pytest.fixture
def run(tmp_path, monkeypatch, capsys):
    path = tmp_path / "keys.json"
    monkeypatch.setenv("U8CO_KEYS_FILE", str(path))
    for name in ("U8CO_TRUST_FILE", "U8CO_OIDC_ISSUER"):
        monkeypatch.delenv(name, raising=False)

    def call(*args: str, code: int = 0) -> dict:
        capsys.readouterr()
        assert cli.main(["keys", *args, "--json"]) == code
        out = capsys.readouterr()
        assert out.out.isascii() and out.out.count("\n") == 1 and out.err == ""
        return json.loads(out.out)

    call.path = path
    return call


def _code(result: dict) -> str:
    assert result["ok"] is False and set(result) == {"ok", "error"}
    return result["error"]["code"]


def test_create_makes_a_working_key_and_stores_no_secret(run) -> None:
    made = run(
        *BASIC, "--write", "--stats", "--allow-operators", "op001, op002", "--deny-operators", "op002",
        "--allow-ips", "192.0.2.10,198.51.100.0/24", "--expires-at", "2099-01-01T00:00:00+08:00",
    )  # fmt: skip
    key_id, secret = split_token(made["token"])
    assert secret not in run.path.read_text(encoding="utf-8")
    key = made["key"]
    assert key.pop("created_at").endswith("Z")
    assert key == {
        "id": key_id, "name": "app-a", "state": "active",
        "read": True, "write": True, "mgmt": False,
        "perm_evaluate": False, "stats": True, "account_ops": False, "on_behalf_header": False,
        "accounts": ["801", "802"], "operators": {"allow": ["op001", "op002"], "deny": ["op002"]},
        "allowed_ips": ["192.0.2.10", "198.51.100.0/24"], "expires_at": "2098-12-31T16:00:00Z", "disabled": False,
    }  # fmt: skip
    caller = KeyStore(str(run.path)).verify(made["token"], "192.0.2.10")
    assert (caller.write, caller.mgmt, caller.stats, caller.accounts) == (True, False, True, frozenset({"801", "802"}))
    listed = run("list")
    assert (listed["file"], [one["id"] for one in listed["keys"]]) == (str(run.path), [key_id])
    assert "secret" not in json.dumps(listed) and secret not in json.dumps(run("show", key_id))


@pytest.mark.skipif(os.name != "posix", reason="Windows 的权限由目录 ACL 决定")
def test_file_permissions(run) -> None:
    run(*BASIC)
    assert stat.S_IMODE(run.path.stat().st_mode) == 0o600
    run.path.chmod(0o640)
    run(*BASIC)
    assert stat.S_IMODE(run.path.stat().st_mode) == 0o640
    assert sorted(item.name for item in run.path.parent.iterdir()) == ["keys.json", "keys.json.lock"]


def test_disable_enable_delete(run) -> None:
    made = run(*BASIC)
    key_id = made["key"]["id"]
    assert run("disable", key_id)["key"]["state"] == "disabled"
    with pytest.raises(KeyRefused, match="disabled"):
        KeyStore(str(run.path)).verify(made["token"], None)
    assert run("enable", key_id)["key"]["state"] == "active"
    assert run("delete", key_id)["key"]["id"] == key_id
    assert run("list")["keys"] == []
    for command in ("show", "disable", "enable", "delete", "rotate"):
        assert _code(run(command, key_id, code=1)) == "not_found"


def test_rotate_keeps_the_settings_and_the_old_key(run) -> None:
    old = run(*BASIC, "--allow-ips", "192.0.2.10")
    fresh = run("rotate", old["key"]["id"])
    changing = {"id", "created_at"}
    assert {k: v for k, v in fresh["key"].items() if k not in changing} == {
        k: v for k, v in old["key"].items() if k not in changing
    }
    assert fresh["old"] == old["key"] and fresh["token"] != old["token"]
    store = KeyStore(str(run.path))
    assert {store.verify(one["token"], "192.0.2.10").identity for one in (old, fresh)} == {"app-a"}
    ended = run("rotate", old["key"]["id"], "--old-valid-hours", "0")
    assert (ended["old"]["state"], ended["key"]["state"]) == ("expired", "active")
    later = run("rotate", fresh["key"]["id"], "--old-valid-hours", "24")["old"]
    left = datetime.fromisoformat(later["expires_at"]) - datetime.now(timezone.utc)
    assert timedelta(hours=23) < left <= timedelta(hours=24)
    assert len(run("list", "--name", "app-a")["keys"]) == 4 and run("list", "--name", "app-b")["keys"] == []


def test_rotate_asks_for_the_expiry_when_the_old_key_has_one(run) -> None:
    old = run(*BASIC, "--expires-days", "10")["key"]
    assert _code(run("rotate", old["id"], code=2)) == "usage"
    assert run("rotate", old["id"], "--no-expiry")["key"]["expires_at"] is None
    # --old-valid-hours 只会提前到期。
    kept = run("rotate", old["id"], "--expires-days", "30", "--old-valid-hours", "9999")["old"]
    assert kept["expires_at"] == old["expires_at"]
    run("disable", old["id"])
    assert _code(run("rotate", old["id"], "--no-expiry", code=1)) == "invalid"


@pytest.mark.parametrize(
    ("args", "code", "name"),
    (
        ((), 2, "usage"),
        (("create", "--name", "app-a", "--read"), 2, "usage"),
        ((*BASIC, "--expires-days", "x"), 2, "usage"),
        ((*BASIC, "--expires-days", "1", "--expires-at", "2099-01-01T00:00:00Z"), 2, "usage"),
        ((*BASIC, "--allow-ips", ","), 2, "usage"),
        ((*BASIC, "--allow-operators", ""), 2, "usage"),
        ((*BASIC, "--wri"), 2, "usage"),
        (("create", "--name", "app-a", "--accounts", "801"), 1, "invalid"),
        (("create", "--name", "app-a", "--accounts", "", "--read"), 1, "invalid"),
        (("create", "--name", "a b", "--accounts", "801", "--read"), 1, "invalid"),
        ((*BASIC, "--expires-days", "0"), 1, "invalid"),
        ((*BASIC, "--expires-at", "2099-01-01"), 1, "invalid"),
        ((*BASIC, "--expires-at", "2020-01-01T00:00:00Z"), 1, "invalid"),
        ((*BASIC, "--allow-ips", "192.0.2.1/24"), 1, "invalid"),
        (("list",), 1, "file_error"),
    ),
)
def test_failures(run, args, code, name) -> None:
    assert _code(run(*args, code=code)) == name
    assert not run.path.exists()


def test_a_bad_file_is_not_overwritten(run) -> None:
    run.path.write_text("{", encoding="utf-8")
    run.path.chmod(0o600)
    assert _code(run(*BASIC, code=1)) == "invalid"
    assert run.path.read_text(encoding="utf-8") == "{"


def test_a_name_used_by_oidc_trust_is_refused(run, monkeypatch) -> None:
    monkeypatch.setenv("U8CO_OIDC_ISSUER", "https://idp.example.com")
    monkeypatch.setenv("U8CO_OIDC_AUDIENCE", "u8co-api")
    monkeypatch.setenv("U8CO_OIDC_NAME", "app-a")
    assert _code(run(*BASIC, code=1)) == "invalid"
    monkeypatch.delenv("U8CO_OIDC_AUDIENCE")
    assert _code(run(*BASIC, code=1)) == "invalid"


def test_the_file_option_and_a_missing_setting(run, monkeypatch, tmp_path) -> None:
    other = tmp_path / "other.json"
    run(*BASIC, "--file", str(other))
    assert other.exists() and not run.path.exists()
    monkeypatch.delenv("U8CO_KEYS_FILE")
    assert _code(run("list", code=2)) == "usage"


def test_a_symlink_is_kept(run, tmp_path) -> None:
    real = tmp_path / "real.json"
    write_keys_file(real)
    run.path.symlink_to(real)
    run(*BASIC)
    assert run.path.is_symlink() and len(json.loads(real.read_text(encoding="utf-8"))["keys"]) == 1


def test_a_held_lock_times_out(run, monkeypatch) -> None:
    monkeypatch.setattr(file_store, "LOCK_WAIT", 0.1)
    with caller_keys_store.edit_document(str(run.path), create=True):
        assert _code(run(*BASIC, code=1)) == "locked"


def test_a_failed_write_leaves_the_old_file(run, monkeypatch) -> None:
    run(*BASIC)
    before = run.path.read_bytes()

    def fail(*_args, **_kwargs) -> None:
        raise OSError(28, "No space left on device")

    monkeypatch.setattr(secure_files.os, "replace", fail)
    monkeypatch.setattr(secure_files, "_win_replace", fail)
    assert _code(run(*BASIC, code=1)) == "file_error"
    assert run.path.read_bytes() == before
    assert not [item for item in run.path.parent.iterdir() if item.name.startswith(".u8co-stage-")]


def test_parallel_creates_lose_nothing(run) -> None:
    command = [sys.executable, "-m", "u8co_api", "keys", *BASIC, "--json"]
    running = [subprocess.Popen(command, stdout=subprocess.PIPE) for _ in range(4)]
    made = {json.loads(one.communicate(timeout=60)[0])["key"]["id"] for one in running}
    assert {one["id"] for one in run("list")["keys"]} == made and len(made) == 4


def test_text_output(run, capsys) -> None:
    assert keys_cli.main(list(BASIC)) == 0
    out = capsys.readouterr().out
    value = out.strip().splitlines()[-1]
    key_id = split_token(value)[0]
    assert "密钥只显示这一次" in out
    for args in (["list"], ["show", key_id], ["disable", key_id], ["enable", key_id], ["rotate", key_id]):
        assert keys_cli.main(args) == 0
        out = capsys.readouterr().out
        assert key_id in out and value not in out
    assert keys_cli.main(["show", "nothing"]) == 1
    assert capsys.readouterr().err.startswith("错误：")


def test_list_shows_no_digest(run, capsys) -> None:
    row = key_row(expires_at="2026-01-02T00:00:00Z")
    write_keys_file(run.path, row)
    assert keys_cli.main(["list"]) == 0
    out = capsys.readouterr().out
    assert ID_A in out and "已到期" in out and row["secret_sha256"] not in out and SECRET not in out


def test_the_entry_command(monkeypatch, capsys) -> None:
    started: list[bool] = []
    monkeypatch.setattr("u8co_api.main.main", lambda: started.append(True))
    assert cli.main([]) == 0 and started == [True]
    assert cli.main(["--help"]) == 0
    assert cli.main(["key", "list"]) == 2 and started == [True]
    assert "u8co-api keys" in capsys.readouterr().err


def test_output_over_the_size_limit_is_not_written(run, monkeypatch) -> None:
    run(*BASIC)
    before = run.path.read_bytes()
    monkeypatch.setattr(file_store, "FILE_LIMIT", len(before) + 10)
    assert _code(run(*BASIC, code=1)) == "file_error"
    assert run.path.read_bytes() == before


@pytest.mark.skipif(os.name != "posix", reason="Windows 不同步目录")
def test_directory_sync_failure_still_returns_the_key(run, monkeypatch, capsys) -> None:
    def broken(folder) -> None:
        raise OSError(5, "Input/output error")

    monkeypatch.setattr(secure_files, "_sync", broken)
    made = run(*BASIC)
    assert made["ok"] is True and "没有同步到磁盘" in made["warning"]
    assert KeyStore(str(run.path)).verify(made["token"], "192.0.2.10").write is False
    assert cli.main(["keys", *BASIC]) == 0
    out = capsys.readouterr()
    assert "u8co_" in out.out and out.err.startswith("警告：")


@pytest.mark.skipif(os.name != "posix", reason="链接和属主只在 POSIX 上有意义")
@pytest.mark.parametrize("kind", ["symlink", "dangling", "hardlink"])
def test_a_planted_lock_file_is_refused(run, tmp_path, monkeypatch, kind: str) -> None:
    changed: list = []
    monkeypatch.setattr(os, "chown", lambda *args, **kwargs: changed.append(args))
    monkeypatch.setattr(os, "fchown", lambda *args: changed.append(args))
    victim = tmp_path / "victim"
    if kind != "dangling":
        victim.write_text("keep", encoding="ascii")
    lock = tmp_path / "keys.json.lock"
    if kind == "hardlink":
        os.link(victim, lock)
    else:
        lock.symlink_to(victim)
    assert _code(run(*BASIC, code=1)) == "file_error"
    assert changed == [] and not run.path.exists()
    assert victim.read_text(encoding="ascii") == "keep" if kind != "dangling" else not victim.exists()


@pytest.mark.skipif(os.name != "posix", reason="属主和权限位只在 POSIX 上有意义")
def test_owner_is_changed_on_the_open_file_only(run, monkeypatch) -> None:
    def by_path(*args, **kwargs):
        raise AssertionError("按路径改属主或权限")

    handles: list = []
    real = os.fstat
    monkeypatch.setattr(os, "chown", by_path)
    monkeypatch.setattr(os, "chmod", by_path)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: handles.append((uid, gid)))
    # 装作以 root 执行：打开着的文件属主与目录不同。
    def as_root(fd: int) -> os.stat_result:
        found = real(fd)
        if not stat.S_ISREG(found.st_mode):
            return found
        return os.stat_result((found.st_mode, 0, 0, 1, 0, 0, 0, 0, 0, 0))

    monkeypatch.setattr(secure_files.os, "fstat", as_root)
    with caller_keys_store.edit_document(str(run.path), create=True):
        pass
    owner = run.path.parent.stat()
    # 锁文件和新文件各一次。
    assert handles == [(owner.st_uid, owner.st_gid)] * 2


def test_a_file_the_service_would_refuse_is_not_written(run, monkeypatch) -> None:
    run(*BASIC)
    before = run.path.read_bytes()
    key_id = json.loads(before)["keys"][0]["id"]
    monkeypatch.setattr(file_store, "exposed", lambda fd, rule: True)
    failed = run("disable", key_id, code=1)
    assert _code(failed) == "file_error" and "ACL" in failed["error"]["message"]
    assert run.path.read_bytes() == before
    assert sorted(p.name for p in run.path.parent.iterdir()) == ["keys.json", "keys.json.lock"]


@pytest.mark.skipif(os.name != "posix" or os.getuid() == 0, reason="需要非 root 的 POSIX 账户")
def test_service_refuses_a_file_of_another_user_but_the_command_reads_it(run, monkeypatch) -> None:
    run(*BASIC)
    monkeypatch.setattr(os, "geteuid", lambda: 54321)
    with pytest.raises(KeyFileError, match="属主"):
        KeyStore(str(run.path))
    assert run("list")["ok"] is True


def test_unencodable_operator_code_is_reported_not_raised(run) -> None:
    failed = run(*BASIC, "--allow-operators", "op\udcff", code=1)
    assert _code(failed) == "invalid"
    assert not run.path.exists()


@pytest.mark.parametrize(("name", "wanted"), [(".gitignore", "keys/"), (".dockerignore", "keys")])
def test_local_secret_files_stay_out_of_git_and_the_image(name: str, wanted: str) -> None:
    lines = (Path(__file__).resolve().parents[1] / name).read_text(encoding="utf-8").splitlines()
    assert {wanted, "*.pfx", "*.p12"} <= set(lines)
