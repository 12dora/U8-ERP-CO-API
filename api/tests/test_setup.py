"""u8co-api setup：生成部署目录、重复运行、检查结果。"""

from __future__ import annotations

import builtins
import getpass
import json
import os
import stat
import sys
from pathlib import Path

import pytest
from u8co_api import cli, setup_dir
from u8co_api import connect_file as cf

from setup_support import SECRET, FakeBridge

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")
ROOT = Path(__file__).resolve().parents[2]


@pytest.fixture
def bridge():
    server = FakeBridge()
    yield server
    server.close()


@pytest.fixture(autouse=True)
def published_image(monkeypatch):
    """发布的镜像里带仓库前缀。"""
    monkeypatch.setenv("U8CO_IMAGE_PREFIX", "ghcr.io/example")


@pytest.fixture
def owners(monkeypatch):
    """假装以 root 运行：按 inode 记下改给谁，没改过的就是实际属主。"""
    changed: dict[int, tuple[int, int]] = {}
    monkeypatch.setattr(setup_dir, "euid", lambda: 0)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: changed.__setitem__(os.fstat(fd).st_ino, (uid, gid)))

    class Owners:
        def __getitem__(self, path: str) -> tuple[int, int]:
            info = os.stat(path)
            return changed.get(info.st_ino, (info.st_uid, info.st_gid))

    return Owners()


def _connect(root: Path, url: str, password: str = "", name: str = "site") -> Path:
    path = root / f"{name}.u8co-connect"
    cf.write(str(path), cf.Connection(url, SECRET, ("801", "802"), ("802",)), password)
    return path


def _setup(root: Path, *extra: str, runtime: str = "native") -> int:
    return cli.main(["setup", "--dir", str(root), "--runtime", runtime, "--non-interactive", *extra])


def _env(root: Path) -> dict[str, str]:
    return setup_dir.parse_env((root / ".env").read_text(encoding="utf-8"))


def _mode(path: Path) -> int:
    return stat.S_IMODE(path.stat().st_mode)


def test_native_setup_then_rerun_changes_nothing(tmp_path, bridge, capsys):
    connect = _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--delete-connect-file") == 0
    out = capsys.readouterr().out
    token = next(line.strip() for line in out.splitlines() if line.strip().startswith("u8co_"))
    assert not connect.exists() and SECRET not in out and "[失败]" not in out
    env = _env(tmp_path)
    assert env["U8CO_BRIDGE_URL"] == bridge.url and env["U8CO_ACCOUNTS"] == "801,802"
    assert env["U8CO_READONLY_ACCOUNTS"] == "802" and env["U8CO_API_HOST"] == "127.0.0.1"
    assert env["U8CO_KEYS_FILE"] == str(tmp_path / "keys" / "u8co-keys.json")
    assert (tmp_path / "secrets" / "bridge.secret").read_text().strip() == SECRET
    assert _mode(tmp_path / "secrets" / "bridge.secret") == 0o400 and _mode(tmp_path / "keys") == 0o700
    assert not (tmp_path / "compose.yml").exists()
    assert SECRET not in (tmp_path / ".env").read_text()
    before = {path: path.read_bytes() for path in tmp_path.rglob("*") if path.is_file()}

    assert _setup(tmp_path) == 0
    again = capsys.readouterr().out
    assert "没有改动" in again and token not in again and "u8co_" not in again
    assert {path: path.read_bytes() for path in before} == before


def test_loaded_settings_start_the_service(tmp_path, bridge, monkeypatch):
    from u8co_api.config import load_settings

    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    for name, value in _env(tmp_path).items():
        monkeypatch.setenv(name, value)
    settings = load_settings()
    assert settings.configured and settings.missing() == [] and settings.read_only_accounts == ("802",)


def test_compose_setup_owners_and_upgrade_keeps_edits(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url.replace("127.0.0.1", "localhost"))
    # 容器里回环地址指容器自己：文件照写，检查报失败。
    assert _setup(tmp_path, runtime="compose") == 1
    assert "回环地址" in capsys.readouterr().out
    env = _env(tmp_path)
    assert (
        env["U8CO_PUBLISH"] == "127.0.0.1:8080"
        and env["U8CO_IMAGE_PREFIX"] == "ghcr.io/example"
        and env["U8CO_VERSION"]
    )
    compose = (tmp_path / "compose.yml").read_text(encoding="utf-8")
    assert "u8-erp-co-api:${U8CO_VERSION}" in compose and "profiles: [events]" in compose
    service = (setup_dir.SERVICE_UID, setup_dir.SERVICE_UID)
    assert owners[str(tmp_path / "secrets" / "bridge.secret")] == service
    assert owners[str(tmp_path / "keys" / "u8co-keys.json")] == service
    user = (tmp_path.stat().st_uid, tmp_path.stat().st_gid)
    assert owners[str(tmp_path / ".env")] == user and _mode(tmp_path / ".env") == 0o644

    text = (
        (tmp_path / ".env")
        .read_text(encoding="utf-8")
        .replace(f"U8CO_VERSION={env['U8CO_VERSION']}", "U8CO_VERSION=9.9.9")
    )
    (tmp_path / ".env").write_text(text + "# 自己加的说明\nU8CO_RPM=90\n", encoding="utf-8")
    (tmp_path / "compose.yml").write_text(compose + "# 改过\n", encoding="utf-8")
    _setup(tmp_path, "--accounts", "801", "--listen", "0.0.0.0:9000", runtime="compose")
    changed = (tmp_path / ".env").read_text(encoding="utf-8")
    assert "# 自己加的说明" in changed and "U8CO_RPM=90" in changed
    after = _env(tmp_path)
    assert after["U8CO_VERSION"] == "9.9.9" and after["U8CO_ACCOUNTS"] == "801"
    assert after["U8CO_READONLY_ACCOUNTS"] == "" and after["U8CO_PUBLISH"] == "0.0.0.0:9000"
    assert (tmp_path / "compose.yml").read_text(encoding="utf-8").endswith("# 改过\n")
    assert "明文 HTTP" in capsys.readouterr().out


def test_source_built_image_needs_a_prefix(tmp_path, bridge, owners, monkeypatch, capsys):
    monkeypatch.delenv("U8CO_IMAGE_PREFIX")
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, runtime="compose") == 1
    assert "--image-prefix" in capsys.readouterr().err and not (tmp_path / ".env").exists()
    _setup(tmp_path, "--image-prefix", "registry.example.com/u8/", runtime="compose")
    assert _env(tmp_path)["U8CO_IMAGE_PREFIX"] == "registry.example.com/u8"
    capsys.readouterr()


def test_compose_refuses_other_accounts(tmp_path, monkeypatch, capsys):
    monkeypatch.setattr(setup_dir, "euid", lambda: 1000)
    assert _setup(tmp_path, runtime="compose") == 1
    assert "--user 0" in capsys.readouterr().err and list(tmp_path.iterdir()) == []


def test_address_and_secret_without_connect_file(tmp_path, bridge, capsys):
    secret = tmp_path / "given.secret"
    secret.write_text(SECRET + "\n")
    options = ("--bridge-url", bridge.url, "--bridge-secret-file", str(secret), "--accounts", "801")
    assert _setup(tmp_path, *options, "--key-name", "app-a", "--key-permissions", "read,write") == 0
    keys = json.loads((tmp_path / "keys" / "u8co-keys.json").read_text())["keys"]
    assert [(row["name"], row["write"], row["accounts"]) for row in keys] == [("app-a", True, "all")]
    assert _setup(tmp_path, "--key-name", "app-a") == 0
    assert len(json.loads((tmp_path / "keys" / "u8co-keys.json").read_text())["keys"]) == 1
    capsys.readouterr()


@pytest.mark.parametrize(
    ("options", "wanted"),
    [
        ((), "--bridge-url"),
        (("--bridge-url", "http://192.0.2.10:18089/u8co"), "--bridge-secret-file"),
        (("--bridge-url", "http://192.0.2.10:18089/"), "U8 连接服务地址无效"),
    ],
)
def test_missing_values_name_the_option(tmp_path, capsys, options, wanted):
    assert _setup(tmp_path, *options) == 1
    assert wanted in capsys.readouterr().err and not (tmp_path / ".env").exists()


def test_protected_connect_file(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url, "示例口令")
    assert _setup(tmp_path) == 1
    assert "--connect-password-file" in capsys.readouterr().err
    password = tmp_path / "password"
    password.write_text("示例口令\n", encoding="utf-8")
    assert _setup(tmp_path, "--connect", "site.u8co-connect", "--connect-password-file", str(password), "--no-key") == 0
    # 不建密钥也写出空名单，服务能启动。
    assert json.loads((tmp_path / "keys" / "u8co-keys.json").read_text())["keys"] == []
    assert "用完后删除" in capsys.readouterr().out


def test_two_connect_files_need_a_choice(tmp_path, capsys):
    for name in ("a", "b"):
        _connect(tmp_path, "http://192.0.2.10:18089/u8co", name=name)
    assert _setup(tmp_path) == 1
    assert "--connect" in capsys.readouterr().err


def test_interactive_asks_only_what_is_missing(tmp_path, bridge, monkeypatch, capsys):
    asked: list[str] = []
    answers = {
        "开放的账套": "801,802",
        "监听地址": "127.0.0.1:9100",
        "名称": "app-b",
        "权限": "",
        "只读": "802",
        "登录测试": "op001",
        "删除": "n",
    }

    def reply(prompt: str) -> str:
        asked.append(prompt)
        return next((value for key, value in answers.items() if key in prompt), "")

    def hidden(prompt: str) -> str:
        asked.append(prompt)
        return SECRET if "密钥" in prompt else "pw-1"

    monkeypatch.setattr(builtins, "input", reply)
    monkeypatch.setattr(getpass, "getpass", hidden)
    monkeypatch.setattr(sys.stdin, "isatty", lambda: True, raising=False)
    assert cli.main(["setup", "--dir", str(tmp_path), "--runtime", "native", "--bridge-url", bridge.url]) == 0
    assert not any("桥地址" in prompt for prompt in asked)
    assert _env(tmp_path)["U8CO_API_PORT"] == "9100" and _env(tmp_path)["U8CO_READONLY_ACCOUNTS"] == "802"
    assert bridge.logins[0]["operator"] == "op001" and bridge.logins[0]["acc"] == "801"
    assert "password" not in bridge.logins[0] and "pw-1" not in (tmp_path / ".env").read_text()
    assert "登录测试通过" in capsys.readouterr().out
    asked.clear()
    assert cli.main(["setup", "--dir", str(tmp_path), "--runtime", "native"]) == 0
    assert asked == []


def _checked(tmp_path, capsys, *extra: str) -> tuple[int, str]:
    code = _setup(tmp_path, "--check", *extra)
    return code, capsys.readouterr().out


def test_events_files_and_merge(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url)
    password = tmp_path / "password"
    password.write_text("pw-1\n")
    options = ("--events", "--events-operator", "801:op001", "--events-password-file", str(password))
    _setup(tmp_path, *options, runtime="compose")
    assert _env(tmp_path)["COMPOSE_PROFILES"] == "events,events-redis"
    config_path = tmp_path / "events" / "config.json"
    config = json.loads(config_path.read_text(encoding="utf-8"))
    assert config["bridge"] == {"base_url": bridge.url, "secret_file": "/run/secrets/u8co_bridge_secret"}
    assert config["accounts"] == [{"acc": "801", "operator_file": "/etc/u8co-events/operator-801.json"}]
    assert config["redis"]["url"] == "redis://redis:6379/0"
    operator = tmp_path / "events" / "operator-801.json"
    assert json.loads(operator.read_text()) == {"acc": "801", "operator": "op001", "password": "pw-1"}
    assert _mode(operator) == 0o400 and owners[str(operator)][0] == setup_dir.SERVICE_UID

    config["accounts"][0]["types"] = ["sale_order"]
    config["poll_interval_seconds"] = 90
    config_path.write_text(json.dumps(config))
    _setup(tmp_path, "--bridge-url", "http://192.0.2.11:18089/u8co", runtime="compose")
    merged = json.loads(config_path.read_text(encoding="utf-8"))
    assert merged["bridge"]["base_url"] == "http://192.0.2.11:18089/u8co"
    assert merged["accounts"][0]["types"] == ["sale_order"] and merged["poll_interval_seconds"] == 90
    capsys.readouterr()


def test_events_need_an_operator(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events") == 1
    assert "--events-operator" in capsys.readouterr().err


def _block(text: str, start: str, end: str) -> list[str]:
    part = text[text.index(start) : text.index(end, text.index(start))]
    return [line.strip() for line in part.splitlines() if line.strip().startswith("- ")]


def test_generated_compose_matches_examples():
    from u8co_api.setup_templates import COMPOSE_YML

    events = (ROOT / "events" / "compose.example.yml").read_text(encoding="utf-8")
    assert _block(COMPOSE_YML, "      - redis-server", "    volumes:") == _block(
        events, "      - redis-server", "    volumes:"
    )
    for part in ("profiles: [events]\n", "profiles: [events-redis]\n", "required: false\n"):
        assert COMPOSE_YML.count(part) == 1
    api = (ROOT / "api" / "compose.example.yml").read_text(encoding="utf-8")
    for line in ("read_only: true", "- no-new-privileges:true", "- ALL", "stop_grace_period: 100s"):
        assert line in api and line in COMPOSE_YML


def test_new_setups_record_statistics_and_daily_audit(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, runtime="compose")
    env = _env(tmp_path)
    assert env["U8CO_STATS_DB"] == "/data/stats.db" and env["U8CO_AUDIT_DIR"] == "/data/audit"
    # config/ 归服务账户，别的账户只读。
    config = tmp_path / "config"
    assert _mode(config) == 0o755 and owners[str(config)] == (setup_dir.SERVICE_UID, setup_dir.SERVICE_UID)
    assert "./config:/config\n" in (tmp_path / "compose.yml").read_text(encoding="utf-8")
    text = (tmp_path / ".env").read_text(encoding="utf-8")
    kept = "".join(line for line in text.splitlines(True) if not line.startswith(("U8CO_STATS_DB", "U8CO_AUDIT_DIR")))
    (tmp_path / ".env").write_text(kept, encoding="utf-8")
    _setup(tmp_path, runtime="compose")
    assert "U8CO_STATS_DB" not in _env(tmp_path)
    capsys.readouterr()


@pytest.mark.parametrize("runtime", ["compose", "native"])
def test_new_setups_can_freeze_writes_at_once(tmp_path, bridge, owners, capsys, runtime):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, runtime=runtime)
    env = _env(tmp_path)
    policy = tmp_path / "config" / "write-policy.json"
    where = "/config" if runtime == "compose" else str(tmp_path / "config")
    assert env["U8CO_WRITE_POLICY_FILE"] == f"{where}/write-policy.json"
    assert json.loads(policy.read_text(encoding="utf-8")) == {"version": 1, "unlisted": "allow"}
    if runtime == "native":
        assert env["U8CO_TRUST_FILE"] == f"{where}/u8co-trust.json"
        assert (tmp_path / "config" / "u8co-trust.json").read_text(encoding="utf-8") == "[]\n"
    else:
        assert owners[str(policy)][0] == setup_dir.SERVICE_UID
    policy.write_text('{"version": 1, "unlisted": "deny"}', encoding="utf-8")
    _setup(tmp_path, runtime=runtime)
    assert "deny" in policy.read_text(encoding="utf-8")
    capsys.readouterr()


@pytest.mark.parametrize(
    "line",
    [
        "U8CO_KEYS_FILE=/srv/other/keys.json",
        "U8CO_BRIDGE_SECRET_FILE=/srv/other/bridge.secret",
        "U8CO_TLS_KEY_FILE=/srv/other/server.key",
    ],
)
def test_setup_does_not_half_manage_other_paths(tmp_path, bridge, capsys, line):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    name = line.partition("=")[0]
    text = (tmp_path / ".env").read_text(encoding="utf-8")
    text = "".join(row for row in text.splitlines(True) if not row.startswith(name)) + line + "\n"
    (tmp_path / ".env").write_text(text, encoding="utf-8")
    before = {path: path.read_bytes() for path in tmp_path.rglob("*") if path.is_file()}
    capsys.readouterr()
    assert _setup(tmp_path, "--accounts", "801") == 1
    error = capsys.readouterr().err
    assert line in error and "--check" in error
    assert {path: path.read_bytes() for path in tmp_path.rglob("*") if path.is_file()} == before


def test_check_reads_the_files_the_service_uses(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    moved = tmp_path / "elsewhere.secret"
    moved.write_text("cd" * 32 + "\n", encoding="ascii")
    moved.chmod(0o400)
    with open(tmp_path / ".env", "a", encoding="utf-8") as handle:
        handle.write(f"U8CO_BRIDGE_SECRET_FILE={moved}\n")
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "U8 连接服务拒绝了请求" in out


@pytest.mark.parametrize(
    ("line", "wanted"),
    [
        ('U8CO_READONLY_EXCEPTIONS=[{"acc":"802","operator":"op001","allow":["*"]}]', "U8CO_READONLY_EXCEPTIONS"),
        ("U8CO_BRIDGE_ROUTES_FILE={root}/config/routes.json", "路由中仍包含账套 802"),
    ],
)
def test_dropping_an_account_checks_what_stays(tmp_path, bridge, capsys, line, wanted):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    (tmp_path / "config" / "routes.json").write_text('{"routes": [{"accounts": ["802"]}]}', encoding="utf-8")
    with open(tmp_path / ".env", "a", encoding="utf-8") as handle:
        handle.write(line.replace("{root}", str(tmp_path)) + "\n")
    before = (tmp_path / ".env").read_bytes()
    capsys.readouterr()
    assert _setup(tmp_path, "--accounts", "801") == 1
    assert wanted in capsys.readouterr().err and (tmp_path / ".env").read_bytes() == before


def test_env_values_round_trip(tmp_path, bridge, capsys):
    root = tmp_path / "a site #1"
    root.mkdir()
    _connect(root, bridge.url)
    assert _setup(root) == 0
    assert f"U8CO_KEYS_FILE='{root}/keys/u8co-keys.json'" in (root / ".env").read_text(encoding="utf-8")
    text = (root / ".env").read_text(encoding="utf-8").replace("801,802", '"801,802"') + "# 说明\nX='a b'\n"
    (root / ".env").write_text(text, encoding="utf-8")
    capsys.readouterr()
    assert _setup(root) == 0
    assert "没有改动" in capsys.readouterr().out and (root / ".env").read_text(encoding="utf-8") == text
    for value in ("plain", "a b", 'it\'s $HOME `x` \\ "q"', ""):
        assert setup_dir.parse_env(f"N={setup_dir.quote_env(value)}") == {"N": value}


def test_a_simulated_bridge_needs_an_explicit_choice(tmp_path, capsys, monkeypatch):
    server = FakeBridge()
    server.health = {"ok": True, "version": "1", "simulated": True}
    try:
        _connect(tmp_path, server.url)
        assert _setup(tmp_path) == 1
        assert "--allow-simulated" in capsys.readouterr().err and not (tmp_path / ".env").exists()
        assert _setup(tmp_path, "--allow-simulated") == 0
        assert "模拟桥可达" in capsys.readouterr().out
        code, out = _checked(tmp_path, capsys)
        assert code == 1 and "模拟桥" in out
    finally:
        server.close()


@pytest.mark.parametrize(
    "url", ["http://bridge.example.com:99999/u8co", "http://[bridge/u8co", "http://bridge.example\n.com/u8co"]
)
def test_a_bad_bridge_address_is_refused_before_writing(tmp_path, capsys, url):
    cf.write(str(tmp_path / "site.u8co-connect"), cf.Connection(url, SECRET, ("801",)))
    assert _setup(tmp_path) == 1
    assert "bridge_url" in capsys.readouterr().err and not (tmp_path / ".env").exists()
    (tmp_path / "site.u8co-connect").unlink()
    secret = tmp_path / "given.secret"
    secret.write_text(SECRET, encoding="ascii")
    options = ("--bridge-url", url, "--bridge-secret-file", str(secret), "--accounts", "801")
    assert _setup(tmp_path, *options) == 1
    assert "U8 连接服务地址无效" in capsys.readouterr().err and not (tmp_path / ".env").exists()


def test_a_missing_key_file_fails_the_check(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    (tmp_path / "keys/u8co-keys.json").unlink()
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "u8co-keys.json 不存在" in out


def _route(root: Path, server: FakeBridge, secret: str) -> None:
    (root / "secrets/route.secret").write_text(secret, encoding="ascii")
    (root / "secrets/route.secret").chmod(0o400)
    row = {"accounts": ["802"], "url": server.url, "secret_file": str(root / "secrets/route.secret")}
    (root / "config/routes.json").write_text(json.dumps({"routes": [row]}), encoding="utf-8")
    with open(root / ".env", "a", encoding="utf-8") as handle:
        handle.write(f"U8CO_BRIDGE_ROUTES_FILE={root}/config/routes.json\n")


def test_check_covers_routed_bridges(tmp_path, bridge, capsys):
    other = FakeBridge(accounts=("802",), secret="cd" * 32)
    bridge.accounts = ("801",)
    try:
        _connect(tmp_path, bridge.url)
        _setup(tmp_path)
        _route(tmp_path, other, "cd" * 32)
        capsys.readouterr()
        code, out = _checked(tmp_path, capsys)
        assert code == 0 and "账套 801 可用" in out and "账套 802 可用" in out and out.count("U8 连接服务可达") == 2
        (tmp_path / "secrets/route.secret").chmod(0o600)
        (tmp_path / "secrets/route.secret").write_text("ef" * 32, encoding="ascii")
        code, out = _checked(tmp_path, capsys)
        assert code == 1 and "U8 连接服务拒绝了请求" in out
        other.health = {"ok": True, "version": "1", "simulated": True}
        assert _setup(tmp_path) == 1
        assert "分流桥 routes[0] 指向模拟桥" in capsys.readouterr().err
    finally:
        other.close()
