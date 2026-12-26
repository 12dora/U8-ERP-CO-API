"""u8co-api backup、restore：文件格式与共用向量、整套还原、只认 setup 管理的部分、失败放回。"""

from __future__ import annotations

import base64
import json
import os
import stat
from pathlib import Path

import pytest
from u8co_api import backup_dir, backup_plan, cli, connect_file, sealed_file, secure_folder, setup_check, setup_dir
from u8co_api import backup_file as bf

from setup_support import SECRET, FakeBridge

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")
VECTORS = json.loads((Path(__file__).parent / "connection_vectors.json").read_text(encoding="utf-8"))
PASSWORD = "示例备份口令-0001"
KEYS = '{"version": 1, "keys": []}\n'


@pytest.fixture
def bridge():
    server = FakeBridge()
    yield server
    server.close()


@pytest.fixture(autouse=True)
def as_root(monkeypatch):
    """假装以 root 运行，改属主什么都不做；还原后的检查依赖属主和真实的桥，这里不跑。"""
    monkeypatch.setattr(setup_dir, "euid", lambda: 0)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: None)
    monkeypatch.setattr(setup_check, "run", lambda found, login=None, allow_simulated=False: [])


@pytest.fixture
def password_file(tmp_path: Path) -> str:
    path = tmp_path / "password"
    path.write_text(PASSWORD + "\n", encoding="utf-8")
    return str(path)


def _setup(root: Path, url: str, *extra: str) -> None:
    secret = root.parent / f"{root.name}.hex"
    secret.write_text(SECRET, encoding="ascii")
    args = ["setup", "--dir", str(root), "--runtime", "compose", "--non-interactive", "--bridge-url", url]
    args += ["--bridge-secret-file", str(secret), "--accounts", "801,802", "--readonly-accounts", "802"]
    args += ["--image-prefix", "ghcr.io/example", "--image-version", "0.2.0", "--key-name", "app-a", *extra]
    cli.main(args)


def _run(command: str, root: Path, password_file: str, *extra: str) -> int:
    base = [command, "--dir", str(root), "--runtime", "compose", "--password-file", password_file]
    return cli.main([*base, *extra])


def _read(root: Path, rel: str) -> str:
    return (root / rel).read_text(encoding="utf-8")


def _document(files: dict[str, tuple[str, str]], platform: str = bf.WINDOWS, **settings: str) -> bytes:
    entries = tuple(bf.Entry(path, text.encode("utf-8"), name) for path, (text, name) in files.items())
    part = bf.Part(bf.API, "0.0.1", "C:\\ProgramData\\U8Co\\api", entries, settings)
    return bf.pack(bf.Backup("2026-01-01T00:00:00Z", "HOST", platform, (part,)), PASSWORD)


@pytest.mark.parametrize("row", VECTORS["backup_vectors"], ids=lambda row: row["name"])
def test_shared_vectors(row):
    kind = sealed_file.Kind(bf.FORMAT, "备份文件", bf.BackupError)
    salt, iv = base64.b64decode(row["salt"]), base64.b64decode(row["iv"])
    made = sealed_file.seal(kind, row["plaintext"].encode(), row["password"], (salt, iv), row["iterations"])
    assert made == row["envelope"]
    loaded = bf.unpack(json.dumps(row["envelope"]).encode(), row["password"])
    assert loaded.part(bf.API).files[0].content == b"demo\n"
    with pytest.raises(connect_file.ConnectFileError):
        connect_file.loads(json.dumps(row["envelope"]).encode(), row["password"])


def test_shared_layout():
    layout = VECTORS["backup_layout"]
    assert list(bf.FILE_SETTINGS) == layout["file_settings"]
    assert {name: list(value) for name, value in bf.MACHINE.items()} == layout["machine"]


@pytest.mark.parametrize(
    "path", ["../x", "/etc/x", "C:/x", "bin/x.json", "config/../x", "config/a.ps1", "config/a\\b", "data/x", "config/x "]
)
def test_unsafe_paths_are_refused(path):
    with pytest.raises(bf.BackupError, match="路径"):
        bf.safe_path(path)


def test_password_and_tamper(password_file):
    data = _document({"config/u8co-trust.json": ("[]", "U8CO_TRUST_FILE")})
    assert b"u8co-trust" not in data
    with pytest.raises(bf.BackupError, match="口令不正确"):
        bf.unpack(data, "别的口令-0000000")
    with pytest.raises(bf.BackupError, match="至少"):
        bf.check_password("short")
    assert bf.is_newer("0.10.0", "0.2.0+x") and not bf.is_newer("0.2.0", "0.2.0") and not bf.is_newer("latest", "1")


def test_backup_and_restore_the_same_directory(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    (root / "config/write-policy.json").write_text('{"version": 1}', encoding="utf-8")
    (root / "data/stats.db").write_bytes(b"x")
    before = {rel: _read(root, rel) for rel in (".env", "keys/u8co-keys.json", "secrets/bridge.secret")}
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    assert stat.S_IMODE(os.stat(out).st_mode) == 0o600
    assert _run("backup", root, password_file, "--out", out) == 1
    paths = {entry.path: entry.setting for entry in bf.unpack(Path(out).read_bytes(), PASSWORD).part(bf.API).files}
    assert paths["keys/u8co-keys.json"] == "U8CO_KEYS_FILE" and "data/stats.db" not in paths
    assert paths["secrets/bridge.secret"] == "U8CO_BRIDGE_SECRET_FILE"
    (root / "keys/u8co-keys.json").write_text(KEYS, encoding="utf-8")
    env = _read(root, ".env").replace(bridge.url, "http://192.0.2.99:18089/u8co").replace("801,802", "801")
    (root / ".env").write_text(env, encoding="utf-8")
    capsys.readouterr()
    assert _run("restore", root, password_file, "--in", out, "--inspect") == 0
    assert "U8CO_BRIDGE_URL" in capsys.readouterr().out and _read(root, "keys/u8co-keys.json") == KEYS
    assert _run("restore", root, password_file, "--in", out) == 1
    assert _read(root, "keys/u8co-keys.json") == KEYS and not (root / "backup").exists()
    assert _run("restore", root, password_file, "--in", out, "--confirm-widening") == 0
    assert {rel: _read(root, rel) for rel in before} == before
    assert stat.S_IMODE(os.stat(root / "secrets/bridge.secret").st_mode) == 0o400
    saved = list((root / "backup").glob("before-restore-*.u8co-backup"))
    assert len(saved) == 1 and bf.unpack(saved[0].read_bytes(), PASSWORD).part(bf.API)


def test_keep_machine_settings_and_image_version(tmp_path, bridge, password_file):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    changed = _read(root, ".env").replace(bridge.url, "http://192.0.2.99:18089/u8co")
    (root / ".env").write_text(changed.replace("U8CO_VERSION=0.2.0", "U8CO_VERSION=0.3.0"), encoding="utf-8")
    assert _run("restore", root, password_file, "--in", out, "--keep-machine-settings") == 0
    env = setup_dir.parse_env((root / ".env").read_text(encoding="utf-8"))
    assert env["U8CO_BRIDGE_URL"] == "http://192.0.2.99:18089/u8co" and env["U8CO_VERSION"] == "0.3.0"


def test_restore_into_an_empty_directory(tmp_path, bridge, password_file):
    _setup(tmp_path / "site", bridge.url)
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", tmp_path / "site", password_file, "--out", out) == 0
    (tmp_path / "new").mkdir()
    assert _run("restore", tmp_path / "new", password_file, "--in", out) == 0
    assert stat.S_IMODE(os.stat(tmp_path / "new/data").st_mode) == 0o700
    for rel in (".env", "compose.yml", "keys/u8co-keys.json", "secrets/bridge.secret"):
        assert _read(tmp_path / "new", rel) == _read(tmp_path / "site", rel)
    assert not (tmp_path / "new/backup").exists()


def test_windows_backup_is_refused_on_linux(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    source = tmp_path / "win.u8co-backup"
    source.write_bytes(_document({"config/api.env": ("U8CO_API_PORT=18090\n", "")}))
    before = _read(root, ".env")
    assert _run("restore", root, password_file, "--in", str(source)) == 1
    assert "restore-config.ps1" in capsys.readouterr().err
    assert _read(root, ".env") == before and not (root / "backup").exists()


@pytest.mark.parametrize("path", ["compose.override.yml", ".ssh/authorized_keys", "venv/lib/x.pth"])
def test_restore_accepts_only_the_managed_set(tmp_path, bridge, password_file, capsys, path):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    source = tmp_path / "bad.u8co-backup"
    files = {".env": ("U8CO_ACCOUNTS=801\n", ""), "compose.yml": ("x\n", ""), path: ("x", "")}
    source.write_bytes(_document(files, bf.LINUX))
    assert _run("restore", root, password_file, "--in", str(source)) == 1
    assert "配置之外" in capsys.readouterr().err and not (root / path).exists()


def test_the_other_runtime_is_refused(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    source = tmp_path / "native.u8co-backup"
    source.write_bytes(_document({".env": ("U8CO_ACCOUNTS=801\n", "")}, bf.LINUX))
    assert _run("restore", root, password_file, "--in", str(source)) == 1
    assert "直接部署" in capsys.readouterr().err


def test_newer_backup_and_bad_keys_are_refused(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    source = tmp_path / "bad.u8co-backup"
    files = {".env": ("A=1\n", ""), "compose.yml": ("x\n", ""), "keys/u8co-keys.json": ("{}", "U8CO_KEYS_FILE")}
    source.write_bytes(_document(files, bf.LINUX))
    before = _read(root, "keys/u8co-keys.json")
    assert _run("restore", root, password_file, "--in", str(source)) == 1
    part = bf.Part(bf.API, "99.0.0", "/x", ())
    source.write_bytes(bf.pack(bf.Backup("2026-01-01T00:00:00Z", "HOST", bf.LINUX, (part,)), PASSWORD))
    assert _run("restore", root, password_file, "--in", str(source)) == 1
    assert "更高版本" in capsys.readouterr().err
    assert _read(root, "keys/u8co-keys.json") == before and not (root / "backup").exists()


def test_restore_means_exactly_the_backed_up_configuration(tmp_path, bridge, password_file, capsys):
    """备份之后多出来的信任配置和设置，还原后都没有。"""
    root = tmp_path / "site"
    _setup(root, bridge.url)
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    (root / "config/u8co-trust.json").write_text("[]", encoding="utf-8")
    (root / "secrets/extra.secret").write_text("x", encoding="utf-8")
    (root / "data/stats.db").write_bytes(b"x")
    with open(root / ".env", "a", encoding="utf-8") as handle:
        handle.write("U8CO_TIMEZONE=+00:00\n")
    capsys.readouterr()
    assert _run("restore", root, password_file, "--in", out, "--inspect") == 0
    assert "还原时删除：config/u8co-trust.json" in capsys.readouterr().out
    assert (root / "config/u8co-trust.json").exists()
    assert _run("restore", root, password_file, "--in", out) == 0
    assert not (root / "config/u8co-trust.json").exists() and not (root / "secrets/extra.secret").exists()
    assert "U8CO_TIMEZONE" not in _read(root, ".env") and (root / "data/stats.db").exists()
    (saved,) = (root / "backup").glob("before-restore-*.u8co-backup")
    kept = {entry.path for entry in bf.unpack(saved.read_bytes(), PASSWORD).part(bf.API).files}
    assert {"config/u8co-trust.json", "secrets/extra.secret"} <= kept


@pytest.mark.parametrize(
    "line",
    [
        "U8CO_TLS_KEY_FILE=/etc/passwd",
        "U8CO_STATS_DB=/data/stats.db\nU8CO_TRUST_FILE=/data/trust.json",
        "U8CO_KEYS_FILE=/keys/other.json",
    ],
)
def test_settings_outside_the_managed_set_are_refused(tmp_path, bridge, password_file, capsys, line):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    env = _read(root, ".env") + line + "\n"
    (root / ".env").write_text(env, encoding="utf-8")
    capsys.readouterr()
    for command in (("backup", "--out", out, "--force"), ("restore", "--in", out)):
        assert _run(command[0], root, password_file, *command[1:]) == 1
        assert line.rsplit("\n", 1)[-1] in capsys.readouterr().err
    assert _read(root, ".env") == env


def test_files_named_by_events_and_routes_must_be_inside(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    routes = {"routes": [{"accounts": ["801"], "secret_file": "/run/secrets/other"}]}
    (root / "config/routes.json").write_text(json.dumps(routes), encoding="utf-8")
    with open(root / ".env", "a", encoding="utf-8") as handle:
        handle.write("U8CO_BRIDGE_ROUTES_FILE=/config/routes.json\n")
    assert _run("backup", root, password_file, "--out", str(tmp_path / "b")) == 1
    assert "routes[0].secret_file=/run/secrets/other" in capsys.readouterr().err


def test_a_missing_referenced_file_fails_the_backup(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    out = str(tmp_path / "site.u8co-backup")
    (root / "config/write-policy.json").unlink()
    assert _run("backup", root, password_file, "--out", out) == 1
    assert "U8CO_WRITE_POLICY_FILE" in capsys.readouterr().err and not os.path.exists(out)
    (root / "config/real.json").write_text("{}", encoding="utf-8")
    (root / "config/write-policy.json").symlink_to(root / "config/real.json")
    assert _run("backup", root, password_file, "--out", out) == 1
    assert _run("restore", root, password_file, "--in", out) == 1


def test_unreadable_directory_fails_the_backup(tmp_path, bridge, password_file, monkeypatch, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    real = os.walk

    def broken(path, onerror=None):
        onerror(PermissionError(13, "没有权限", path))
        return real(path)

    monkeypatch.setattr(os, "walk", broken)
    assert _run("backup", root, password_file, "--out", str(tmp_path / "b")) == 1
    assert "无法读取目录" in capsys.readouterr().err


def test_kept_bridge_url_reaches_the_event_service(tmp_path, bridge, password_file):
    root = tmp_path / "site"
    secret = tmp_path / "events.password"
    secret.write_text("pw-1\n", encoding="utf-8")
    _setup(root, bridge.url, "--events", "--events-operator", "801:op001", "--events-password-file", str(secret))
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    other = "http://192.0.2.99:18089/u8co"
    (root / ".env").write_text(_read(root, ".env").replace(bridge.url, other), encoding="utf-8")
    assert _run("restore", root, password_file, "--in", out, "--keep-machine-settings") == 0
    assert json.loads(_read(root, "events/config.json"))["bridge"]["base_url"] == other
    assert setup_dir.parse_env((root / ".env").read_text(encoding="utf-8"))["U8CO_BRIDGE_URL"] == other


def test_failed_write_puts_everything_back(tmp_path, bridge, password_file, monkeypatch):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    (root / "keys/u8co-keys.json").write_text(KEYS, encoding="utf-8")
    (root / ".env").write_text(_read(root, ".env") + "U8CO_TIMEZONE=+00:00\n", encoding="utf-8")
    (root / "config/extra.json").write_text("{}", encoding="utf-8")
    (root / "secrets/bridge.secret").chmod(0o600)
    found = setup_dir.layout(str(root), setup_dir.COMPOSE)
    plan = backup_plan.make(bf.unpack(Path(out).read_bytes(), PASSWORD), found, False)
    rels = (".env", "keys/u8co-keys.json", "config/extra.json", "secrets/bridge.secret")

    def state():
        return {rel: (_read(root, rel), os.stat(root / rel).st_mode, os.stat(root / rel).st_ino) for rel in rels}

    before = state()
    real = secure_folder.Folder.move

    def move(folder, name, into, new):
        # 最后一个文件换不上：前面删掉和换过的都要换回。
        if name == "new" and new == "bridge.secret":
            raise OSError("磁盘已满")
        real(folder, name, into, new)

    monkeypatch.setattr(secure_folder.Folder, "move", move)
    with pytest.raises(setup_dir.SetupError, match="已恢复原文件"):
        backup_dir.apply(found, plan.files, plan.settings, plan.removed)
    # 内容、权限和原来的文件本身都回来了。
    assert state() == before
    assert not list(root.rglob(".u8co-stage-*"))


def test_a_linked_compose_file_fails_the_backup(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    (root / "compose.yml").rename(tmp_path / "real.yml")
    (root / "compose.yml").symlink_to(tmp_path / "real.yml")
    capsys.readouterr()
    assert _run("backup", root, password_file, "--out", str(tmp_path / "b")) == 1
    assert "compose.yml" in capsys.readouterr().err and not (tmp_path / "b").exists()


def test_push_files_are_backed_up_and_a_new_address_needs_the_flag(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    secret = tmp_path / "events.password"
    secret.write_text("pw-1\n", encoding="utf-8")
    url = "https://app.example.com/u8co?token=t-1"
    options = ("--events-push-url", url, "--events-operator", "801:op001", "--events-password-file", str(secret))
    _setup(root, bridge.url, *options)
    config = json.loads(_read(root, "events/config.json"))
    config["push"]["ca_file"] = "/etc/u8co-events/ca.pem"
    (root / "events/config.json").write_text(json.dumps(config), encoding="utf-8")
    out = str(tmp_path / "site.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 1
    assert "push.ca_file" in capsys.readouterr().err
    (root / "events/ca.pem").write_text("CA", encoding="utf-8")
    assert _run("backup", root, password_file, "--out", out) == 0
    signed = _read(root, "events/push.secret")

    assert _run("restore", root, password_file, "--in", out) == 0
    assert "事件推送" not in capsys.readouterr().out
    config["push"]["url"] = "https://other.example.com/hook"
    (root / "events/config.json").write_text(json.dumps(config), encoding="utf-8")
    (root / "events/push.secret").unlink()
    assert _run("restore", root, password_file, "--in", out) == 1
    printed = capsys.readouterr()
    assert "[放宽] 事件推送地址" in printed.out and "将发往 https://app.example.com\n" in printed.out
    assert "token=" not in printed.out and "--confirm-widening" in printed.err
    assert _run("restore", root, password_file, "--in", out, "--confirm-widening") == 0
    assert _read(root, "events/push.secret") == signed
    assert stat.S_IMODE(os.stat(root / "events/push.secret").st_mode) == 0o400
    assert json.loads(_read(root, "events/config.json"))["push"]["url"] == url


def test_a_moved_deployment_remaps_only_the_event_file_fields(tmp_path, bridge, password_file):
    old, new = tmp_path / "site", tmp_path / "moved"
    secret = tmp_path / "events.password"
    secret.write_text("pw-1\n", encoding="utf-8")
    args = ["--runtime", "native", "--non-interactive"]
    cli.main(["setup", "--dir", str(old), *args, "--bridge-url", bridge.url, "--accounts", "801", "--no-key",
              "--bridge-secret-file", str(_hex(tmp_path)), "--events-push-url", "https://app.example.com/a",
              "--events-operator", "801:op001", "--events-password-file", str(secret)])
    config = json.loads(_read(old, "events/config.json"))
    # 地址里恰好有旧目录时不能跟着改。
    url = f"https://app.example.com{old}/hook"
    config["push"].update(url=url, ca_file=f"{old}/events/ca.pem")
    config["redis"] = {"password_file": f"{old}/events/redis.password"}
    (old / "events/config.json").write_text(json.dumps(config), encoding="utf-8")
    (old / "events/ca.pem").write_text("CA", encoding="utf-8")
    out = str(tmp_path / "site.u8co-backup")
    base = ["--runtime", "native", "--password-file", password_file]
    assert cli.main(["backup", "--dir", str(old), *base, "--out", out]) == 0
    cli.main(["restore", "--dir", str(new), *base, "--in", out])
    moved = json.loads(_read(new, "events/config.json"))
    assert moved["push"] == {"url": url, "secret_file": f"{new}/events/push.secret", "ca_file": f"{new}/events/ca.pem"}
    assert moved["accounts"][0]["operator_file"] == f"{new}/events/operator-801.json"
    assert moved["bridge"]["secret_file"] == f"{new}/secrets/bridge.secret"
    assert moved["redis"]["password_file"] == f"{new}/events/redis.password"
    assert moved["state_path"] == f"{new}/data/events-state.sqlite3"


def _hex(tmp_path: Path) -> Path:
    path = tmp_path / "bridge.hex"
    path.write_text(SECRET, encoding="ascii")
    return path
