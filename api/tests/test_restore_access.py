"""还原与 setup 重跑：按用途定权限、放宽项要确认、部署目录里的链接不跟随。"""

from __future__ import annotations

import io
import json
import os
import stat
import sys
from dataclasses import replace
from pathlib import Path

import pytest
from u8co_api import (
    backup_dir,
    backup_file,
    backup_plan,
    backup_widening,
    cli,
    managed_dir,
    setup_apply,
    setup_check,
    setup_dir,
)
from u8co_api.private_file import private_enough

from key_support import key_row

pytestmark = pytest.mark.skipif(os.name != "posix", reason="用例按 POSIX 权限位和链接断言")
PASSWORD = "示例备份口令-0001"
SECRET = "a" * 64


@pytest.fixture(autouse=True)
def as_root(monkeypatch):
    changed: list = []
    monkeypatch.setattr(setup_dir, "euid", lambda: 0)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: changed.append(os.fstat(fd).st_ino))
    monkeypatch.setattr(setup_check, "run", lambda found, login=None, allow_simulated=False: [])
    return changed


def _put(path: Path, text: str, mode: int = 0o644) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    path.chmod(mode)


def _keys(root: Path, **row: object) -> None:
    _put(root / "keys/u8co-keys.json", json.dumps({"version": 1, "keys": [key_row(**row)]}), 0o600)


def _site(root: Path, accounts: str = "801") -> None:
    env = {
        "U8CO_BRIDGE_URL": "http://192.0.2.10:18089/u8co",
        "U8CO_ACCOUNTS": accounts,
        "U8CO_BRIDGE_SECRET_FILE": str(root / "secrets/bridge.secret"),
        "U8CO_KEYS_FILE": str(root / "keys/u8co-keys.json"),
        "U8CO_TLS_CERT_FILE": str(root / "config/server.crt"),
        "U8CO_TLS_KEY_FILE": str(root / "config/private.pem"),
    }
    _put(root / ".env", "".join(f"{name}={value}\n" for name, value in env.items()), 0o600)
    _put(root / "secrets/bridge.secret", SECRET, 0o400)
    _put(root / "config/server.crt", "CERT")
    _put(root / "config/private.pem", "PRIVATE KEY", 0o600)
    _keys(root)


def _run(command: str, root: Path, tmp_path: Path, *extra: str) -> int:
    password = tmp_path / "password"
    _put(password, PASSWORD + "\n", 0o600)
    base = [command, "--dir", str(root), "--runtime", "native", "--password-file", str(password)]
    return cli.main([*base, *extra])


def _mode(path: Path) -> int:
    return stat.S_IMODE(os.stat(path).st_mode)


def test_private_files_come_back_private(tmp_path: Path) -> None:
    root, out = tmp_path / "site", str(tmp_path / "b.u8co-backup")
    _site(root)
    assert _run("backup", root, tmp_path, "--out", out) == 0
    (root / "config/private.pem").unlink()
    (root / "secrets/bridge.secret").unlink()
    assert _run("restore", root, tmp_path, "--in", out) == 0
    for rel in ("config/private.pem", "secrets/bridge.secret", "keys/u8co-keys.json"):
        with open(root / rel, "rb") as handle:
            assert private_enough(str(root / rel), handle.fileno()), rel
    # 现有的 .env 权限更严，保留；公开的证书按 0644。
    assert _mode(root / ".env") == 0o600 and _mode(root / "config/server.crt") == 0o644


def test_native_restore_into_another_directory_moves_the_paths(tmp_path: Path) -> None:
    root, moved, out = tmp_path / "site", tmp_path / "new site", str(tmp_path / "b.u8co-backup")
    _site(root)
    assert _run("backup", root, tmp_path, "--out", out) == 0
    moved.mkdir()
    assert _run("restore", moved, tmp_path, "--in", out) == 0
    text = (moved / ".env").read_text(encoding="utf-8")
    assert f"U8CO_KEYS_FILE='{moved}/keys/u8co-keys.json'\n" in text and f"{root}/" not in text
    assert _mode(moved / "data") == 0o700


def test_a_move_remaps_file_settings_only() -> None:
    env = "U8CO_BRIDGE_URL=http://srv/u8co\nU8CO_KEYS_FILE=/srv/keys/u8co-keys.json\nU8CO_STATS_DB=/srv/data/s.db\n"
    moved = backup_plan._moved(".env", env.encode("utf-8"), "/srv", "/opt").decode("utf-8")
    assert setup_dir.parse_env(moved) == {
        "U8CO_BRIDGE_URL": "http://srv/u8co",
        "U8CO_KEYS_FILE": "/opt/keys/u8co-keys.json",
        "U8CO_STATS_DB": "/opt/data/s.db",
    }
    row = {"accounts": ["801"], "url": "http://srv/u8co", "secret_file": "/srv/config/b.secret"}
    data = json.dumps({"routes": [row]}).encode("utf-8")
    routes = json.loads(backup_plan._moved("config/routes.json", data, "/srv", "/opt"))["routes"]
    assert routes == [{**row, "secret_file": "/opt/config/b.secret"}]


def test_a_restore_that_widens_needs_the_flag(tmp_path: Path, capsys) -> None:
    root, out = tmp_path / "site", str(tmp_path / "b.u8co-backup")
    _site(root, "801,802")
    assert _run("backup", root, tmp_path, "--out", out) == 0
    _keys(root, disabled=True)
    _site_env = (root / ".env").read_text(encoding="utf-8").replace("801,802", "801")
    _put(root / ".env", _site_env, 0o600)
    disabled = (root / "keys/u8co-keys.json").read_bytes()
    capsys.readouterr()
    assert _run("restore", root, tmp_path, "--in", out, "--inspect") == 0
    shown = capsys.readouterr().out
    assert "[放宽] 账套 802 加入可访问名单" in shown and "当前已停用或到期，还原后将重新启用" in shown
    assert _run("restore", root, tmp_path, "--in", out) == 1
    assert "--confirm-widening" in capsys.readouterr().err
    assert (root / "keys/u8co-keys.json").read_bytes() == disabled and not (root / "backup").exists()
    assert _run("restore", root, tmp_path, "--in", out, "--confirm-widening") == 0
    assert (root / "keys/u8co-keys.json").read_bytes() != disabled


def test_a_restore_lists_accounts_that_move_to_another_bridge(tmp_path: Path, capsys) -> None:
    root, out = tmp_path / "site", str(tmp_path / "b.u8co-backup")
    _site(root, "801,802")
    assert _run("backup", root, tmp_path, "--out", out) == 0
    row = {"accounts": ["802"], "url": "http://192.0.2.9:18089/u8co", "secret_file": f"{root}/secrets/route.secret"}
    _put(root / "config/routes.json", json.dumps({"routes": [row]}))
    _put(root / "secrets/route.secret", "ab" * 32, 0o400)
    with open(root / ".env", "a", encoding="utf-8") as handle:
        handle.write(f"U8CO_BRIDGE_ROUTES_FILE={root}/config/routes.json\n")
    capsys.readouterr()
    assert _run("restore", root, tmp_path, "--in", out, "--inspect") == 0
    shown = [line for line in capsys.readouterr().out.splitlines() if "的桥地址" in line]
    assert len(shown) == 1 and "账套 802" in shown[0] and shown[0].endswith("本机 http://192.0.2.9:18089/u8co")


def _state(env: dict | None = None, **texts: str) -> dict:
    return {"env": env or {}, **texts}


def test_widening_of_accounts_and_settings() -> None:
    old = _state({"U8CO_ACCOUNTS": "801,802", "U8CO_READONLY_ACCOUNTS": "801,802", "U8CO_PUBLISH": "127.0.0.1:8080"})
    new = _state(
        {
            "U8CO_ACCOUNTS": "801,803",
            "U8CO_READONLY_ACCOUNTS": "803",
            "U8CO_PUBLISH": "0.0.0.0:8080",
            "U8CO_OIDC_ISSUER": "https://idp.example.com",
            "U8CO_ACCOUNT_OPS_SECRET_FILE": "/config/account-ops.hex",
        },
        compose="b",
    )
    found = backup_widening.widening({**old, "compose": "a"}, new)
    assert found[:2] == ["账套 803 加入可访问名单（只读）", "账套 801 由只读变为可写"]
    assert [text[:6] for text in found[2:]] == ["环境变量定义", "账套维护接口", "监听地址 U", "compos"]
    assert backup_widening.widening(new, {**old, "compose": "b"}) == ["账套 802 加入可访问名单（只读）"]


def test_widening_of_compose_override() -> None:
    same = _state(compose_override="services: {}\n")
    other = _state(compose_override="services:\n  u8co-api:\n    user: '0'\n")
    empty = _state(compose_override="")
    assert backup_widening.widening(same, same) == []
    assert backup_widening.widening(same, _state()) == []
    assert backup_widening.widening(empty, empty) == []
    assert backup_widening.widening(same, empty)[0].startswith("compose.override.yml 与当前配置不同")
    assert backup_widening.widening(same, other)[0].startswith("compose.override.yml 与当前配置不同")
    assert backup_widening.widening(_state(), other)[0].startswith("compose.override.yml 与当前配置不同")


def test_widening_of_keys_and_trust() -> None:
    def keys(**row: object) -> str:
        return json.dumps({"version": 1, "keys": [key_row(**row)]})

    def trust(**extra: object) -> str:
        row = {"name": "app-a", "issuer": "https://idp.example.com", "audience": "u8co", **extra}
        return json.dumps([row])

    narrow = _state(keys=keys(accounts=["801"], allowed_ips=["192.0.2.0/28"]), trust=trust(accounts=["801"]))
    wide = _state(keys=keys(write=True, accounts="all"), trust=trust(stats=True, write_scope="u8.write"))
    found = backup_widening.widening(narrow, wide)
    assert "权限变宽: 写、账套、来源地址" in found[0]
    assert found[1].endswith("调用统计、账套、认证和授权条件")
    assert backup_widening.widening(wide, narrow)[1:] == []
    assert "还原后将接受" in backup_widening.widening(_state(trust=trust(disabled=True)), _state(trust=trust()))[0]


def test_widening_of_the_write_policy() -> None:
    env = {"U8CO_WRITE_POLICY_FILE": "/config/write-policy.json"}
    strict = '{"version": 1, "accounts": {"801": {"allow": [{"type": "gl", "ops": ["create"]}]}}}'
    wide = '{"version": 1, "unlisted": "allow"}'
    old, new = _state(env, policy=strict), _state(env, policy=wide)
    assert all(text.startswith("写入策略: ") for text in backup_widening.widening(old, new))
    assert backup_widening.widening(old, new) and backup_widening.widening(new, old) == []
    assert backup_widening.widening(old, _state()) == ["写入策略不再启用，全部写入放行"]
    # 现在的策略不比全部放行严：没有放宽。
    assert backup_widening.widening(new, _state()) == []
    assert "当前没有可用的策略" in backup_widening.widening(_state(env), new)[0]
    assert backup_widening.widening(old, _state(env, policy="{")) == []


def test_widening_of_the_event_push_address() -> None:
    def events(url: str, kind: str = "http") -> str:
        return json.dumps({"publisher": {"kind": kind}, "push": {"url": url}})

    def found(old: str | None, new: str | None) -> list[str]:
        return backup_widening.widening(_state(events=old), _state(events=new))

    one, two = "https://app.example.com/a", "https://app.example.com/b"
    for before in (None, events(one, "redis"), events(two), "{"):
        assert found(before, events(one)) == ["事件推送地址与当前配置不同，单据内容将发往 https://app.example.com"]
    for before, after in ((events(one), events(one)), (events(one), events(one, "redis")), (events(one), None)):
        assert found(before, after) == []
    hidden = found(None, events("https://u:p@app.example.com:8443/hooks/DEMO-001?token=t"))
    assert hidden == ["事件推送地址与当前配置不同，单据内容将发往 https://app.example.com:8443"]
    assert "地址格式无效" in found(None, events("http://["))[0]


def test_the_push_address_is_read_like_the_event_service_reads_it() -> None:
    document = {"publisher": {"kind": " http "}, "push": {"url": " https://app.example.com/a\n"}}
    new = json.dumps(document)
    assert managed_dir.push_settings(new.encode("utf-8")) == {"url": "https://app.example.com/a"}
    assert backup_widening.widening(_state(), _state(events=new)) == [
        "事件推送地址与当前配置不同，单据内容将发往 https://app.example.com"
    ]


def test_restore_review_reads_two_configurations(monkeypatch, capsys) -> None:
    pair = {"current": _state({"U8CO_ACCOUNTS": "801"}), "new": _state({"U8CO_ACCOUNTS": "801,802"})}
    monkeypatch.setattr(sys, "stdin", io.TextIOWrapper(io.BytesIO(json.dumps(pair).encode())))
    assert cli.main(["restore-review"]) == 0
    body = json.loads(capsys.readouterr().out)
    assert body == {"ok": True, "widening": ["账套 802 加入可访问名单（可写）"]}
    monkeypatch.setattr(sys, "stdin", io.TextIOWrapper(io.BytesIO(b"{}")))
    assert cli.main(["restore-review"]) == 1


def test_setup_rerun_does_not_follow_planted_links(tmp_path: Path, as_root: list, capsys) -> None:
    """服务账户在部署目录里放链接，root 重跑 setup 时不能改到链接指向的东西。"""
    (tmp_path / "etc").mkdir()
    (tmp_path / "etc").chmod(0o755)
    _put(tmp_path / "etc/shadow", "hashes", 0o640)
    root = tmp_path / "site"
    (root / "keys").mkdir(parents=True)
    (root / "keys/x").symlink_to(tmp_path / "etc/shadow")
    found = setup_dir.Layout(str(root), setup_dir.NATIVE, service=(999, 999), user=(999, 999))
    writer = setup_dir.Writer(found)
    setup_apply._directories(writer)
    writer.own_tree(found.path("keys"), found.service)
    assert "没有改属主" in capsys.readouterr().err
    assert os.stat(tmp_path / "etc/shadow").st_ino not in as_root
    (root / "data").rmdir()
    (root / "data").symlink_to(tmp_path / "etc")
    with pytest.raises(setup_dir.SetupError):
        setup_apply._directories(writer)
    assert _mode(tmp_path / "etc") == 0o755 and os.stat(tmp_path / "etc").st_ino not in as_root
    with pytest.raises(setup_dir.SetupError):
        backup_dir.apply(found, {"data/x": b"y"}, {})
    assert not (tmp_path / "etc/x").exists()


VECTORS = json.loads((Path(__file__).parent / "connection_vectors.json").read_text(encoding="utf-8"))


@pytest.mark.parametrize("case", VECTORS["widening"], ids=lambda case: case["name"])
def test_widening_vectors(case: dict) -> None:
    assert backup_widening.widening(_state(case["current"]), _state(case["new"])) == case["expect"]


def test_owner_and_mode_follow_the_use_of_a_file() -> None:
    found = setup_dir.Layout("/srv/site", setup_dir.COMPOSE, service=(10001, 10001), user=(1000, 1000))
    settings = {
        "config/policy.json": managed_dir.POLICY,
        "config/idp.json": managed_dir.TRUST,
        "config/write-policy.json.key": "U8CO_TLS_KEY_FILE",
        "config/a.crt": "U8CO_TLS_CERT_FILE",
        "config/a.crt.prev": "U8CO_TLS_KEY_FILE",
    }

    def access(rel: str) -> tuple:
        one = managed_dir.access(found, rel, settings)
        return one.owner, one.mode

    service, user = (10001, 10001), (1000, 1000)
    edited = ("config/policy.json", "config/policy.json.prev", "config/idp.json", "config/u8co-trust.json")
    assert {access(rel) for rel in (*edited, "config/write-policy.json.prev")} == {(service, 0o644)}
    # 名字像策略文件的私钥仍按私钥。
    private = ("config/write-policy.json.key", "config/unknown", "config/a.crt.prev")
    assert {access(rel) for rel in private} == {(service, 0o400)}
    assert access(".env") == access("compose.yml") == (user, 0o644)
    assert access("compose.override.yml") == (user, 0o600)
    assert access("config/a.crt") == access("events/config.json") == (None, 0o644)


def test_a_file_with_certificate_and_key_is_private(tmp_path: Path) -> None:
    root, moved, out = tmp_path / "site", tmp_path / "moved", str(tmp_path / "b.u8co-backup")
    _site(root)
    text = (root / ".env").read_text(encoding="utf-8")
    _put(root / ".env", text.replace("server.crt", "server.pem").replace("private.pem", "server.pem"))
    _put(root / "config/server.pem", "CERT AND KEY", 0o600)
    assert _run("backup", root, tmp_path, "--out", out) == 0
    moved.mkdir()
    assert _run("restore", moved, tmp_path, "--in", out) == 0
    assert _mode(moved / "config/server.pem") == 0o400


def test_a_restored_trust_file_belongs_to_the_service(tmp_path: Path, monkeypatch) -> None:
    root, given = tmp_path / "site", {}
    _put(root / "config/u8co-trust.json", "[]", 0o600)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: given.__setitem__(os.fstat(fd).st_ino, uid))
    found = setup_dir.Layout(str(root), setup_dir.COMPOSE, service=(10001, 10001), user=(0, 0))
    backup_dir.apply(found, {"config/u8co-trust.json": b"[ ]"}, {"config/u8co-trust.json": managed_dir.TRUST})
    path = root / "config/u8co-trust.json"
    assert _mode(path) == 0o600 and given[path.stat().st_ino] == 10001


def test_setup_does_not_read_through_links(tmp_path: Path, capsys) -> None:
    root, out = tmp_path / "site", tmp_path / "b"
    _site(root)
    (root / ".env").rename(tmp_path / "root-only")
    (root / ".env").symlink_to(tmp_path / "root-only")
    found = setup_dir.Layout(str(root), setup_dir.NATIVE)
    with pytest.raises(setup_dir.SetupError, match="链接"):
        setup_dir.read_env(found)
    assert _run("backup", root, tmp_path, "--out", str(out)) == 1
    assert "链接" in capsys.readouterr().err and not out.exists()


def test_restore_refuses_files_it_cannot_back_up(tmp_path: Path, capsys) -> None:
    """部署目录丢了 .env：现有的信任配置不能在没有备份的情况下删掉。"""
    root, out = tmp_path / "site", str(tmp_path / "b.u8co-backup")
    _site(root)
    assert _run("backup", root, tmp_path, "--out", out) == 0
    _put(root / "config/u8co-trust.json", "[]")
    for text in (None, ""):
        (root / ".env").unlink()
        if text is not None:
            _put(root / ".env", text)
        before = {path: path.read_bytes() for path in root.rglob("*") if path.is_file()}
        assert _run("restore", root, tmp_path, "--in", out, "--confirm-widening") == 1
        assert "config/u8co-trust.json" in capsys.readouterr().err
        assert {path: path.read_bytes() for path in root.rglob("*") if path.is_file()} == before
        _put(root / ".env", "")


def test_a_backup_without_a_key_file_restores_an_empty_list(tmp_path: Path, capsys) -> None:
    root, out = tmp_path / "site", tmp_path / "b.u8co-backup"
    _site(root)
    assert _run("backup", root, tmp_path, "--out", str(out)) == 0
    loaded = backup_file.unpack(out.read_bytes(), PASSWORD)
    (part,) = loaded.parts
    part = replace(part, files=tuple(one for one in part.files if one.path != "keys/u8co-keys.json"))
    out.write_bytes(backup_file.pack(replace(loaded, parts=(part,)), PASSWORD))
    capsys.readouterr()
    assert _run("restore", root, tmp_path, "--in", str(out)) == 0
    assert "将还原为空名单" in capsys.readouterr().out
    assert (root / "keys/u8co-keys.json").read_bytes() == managed_dir.EMPTY_KEYS
