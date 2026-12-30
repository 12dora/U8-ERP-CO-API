"""u8co-api setup 的配对、密钥文件、JSON 输出、HTTPS 选项及参数冲突校验。"""

from __future__ import annotations

import builtins
import errno
import getpass
import io
import json
import os
import sys

import pytest
from cryptography.hazmat.primitives import serialization
from pair_peer import PairServer, PeerConfig
from setup_support import SECRET, FakeBridge
from tests.test_setup import _connect, _env, _mode, _setup
from u8co_api import cli, keys_cli, setup_dir
from u8co_api import connect_file as cf
from u8co_api.caller_keys_file import KeyFileError
from u8co_api.setup_templates import COMPOSE_YML

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")
CODE_SHOWN = "7K3M-Q9TX-2B4F-VWHJ"
PEM = serialization.Encoding.PEM


@pytest.fixture
def bridge():
    server = FakeBridge()
    yield server
    server.close()


@pytest.fixture(autouse=True)
def published_image(monkeypatch):
    monkeypatch.setenv("U8CO_IMAGE_PREFIX", "ghcr.io/example")


@pytest.fixture
def owners(monkeypatch):
    changed: dict[int, tuple[int, int]] = {}
    monkeypatch.setattr(setup_dir, "euid", lambda: 0)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: changed.__setitem__(os.fstat(fd).st_ino, (uid, gid)))

    class Owners:
        def __getitem__(self, path: str) -> tuple[int, int]:
            info = os.stat(path)
            return changed.get(info.st_ino, (info.st_uid, info.st_gid))

    return Owners()


def _pair_server(bridge_url: str, accounts=("801", "802"), read_only=("802",)) -> PairServer:
    server = PairServer(PeerConfig(CODE_SHOWN, bridge_url, SECRET, accounts, read_only))
    server.start()
    return server


def test_pair_setup_asks_nothing_even_on_tty(tmp_path, bridge, monkeypatch, capsys):
    server = _pair_server(bridge.url)
    # 即使目录里已有连接文件，--pair 也忽略它。
    _connect(tmp_path, "http://192.0.2.50:18089/u8co")
    asked = []
    monkeypatch.setattr(sys.stdin, "isatty", lambda: True, raising=False)
    monkeypatch.setattr(builtins, "input", lambda prompt: asked.append(prompt) or "")
    try:
        # 故意不传 --non-interactive，验证 --pair 不提问。
        code = cli.main(["setup", "--dir", str(tmp_path), "--runtime", "native", "--pair", server.address, "--pair-code", CODE_SHOWN])
        # bridge_url 被设为配对地址（127.0.0.1:<pair_port>/u8co），检查该端口无桥所以返回 1，但配置已完整写入。
        assert code == 1 and asked == []
        env = _env(tmp_path)
        assert env["U8CO_BRIDGE_URL"] == f"http://127.0.0.1:{server.port}/u8co"
        assert env["U8CO_ACCOUNTS"] == "801,802"
        assert env["U8CO_READONLY_ACCOUNTS"] == "802"
        assert env["U8CO_API_HOST"] == "127.0.0.1" and env["U8CO_API_PORT"] == "8080"
        keys = json.loads((tmp_path / "keys/u8co-keys.json").read_text(encoding="utf-8"))["keys"]
        assert [(row["name"], row.get("read", False), row.get("write", False)) for row in keys] == [("app", True, False)]
    finally:
        server.close()
        capsys.readouterr()


def test_pair_code_file_and_stdin(tmp_path, monkeypatch, capsys):
    server = _pair_server("http://192.0.2.10:18089/u8co", accounts=("801",), read_only=())
    try:
        code_file = tmp_path / "pair.code"
        code_file.write_text(CODE_SHOWN + "\n", encoding="utf-8")
        dir_a = tmp_path / "a"
        dir_a.mkdir()
        _setup(dir_a, "--pair", server.address, "--pair-code-file", str(code_file))
        assert _env(dir_a)["U8CO_ACCOUNTS"] == "801"

        dir_b = tmp_path / "b"
        dir_b.mkdir()
        monkeypatch.setattr(sys, "stdin", io.StringIO(CODE_SHOWN + "\n"))
        _setup(dir_b, "--pair", server.address, "--pair-code-file", "-")
        assert _env(dir_b)["U8CO_ACCOUNTS"] == "801"
    finally:
        server.close()
        capsys.readouterr()


def test_key_file_hides_key_from_screen_and_sets_permissions(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url)
    key_file = tmp_path / "app.key"
    assert _setup(tmp_path, "--key-file", str(key_file), runtime="compose") == 1  # 回环地址
    io_out = capsys.readouterr()
    token = key_file.read_text(encoding="ascii").strip()
    assert token.startswith("u8co_")
    assert token not in io_out.out and token not in io_out.err and "u8co_" not in io_out.out
    assert _mode(key_file) == 0o600
    assert owners[str(key_file)] == (tmp_path.stat().st_uid, tmp_path.stat().st_gid)

    # 重复运行不覆盖已有 key_file，且不输出密钥。
    key_file.write_text("kept\n", encoding="ascii")
    _setup(tmp_path, "--key-file", str(key_file), runtime="compose")
    assert key_file.read_text(encoding="ascii") == "kept\n"
    capsys.readouterr()


def test_json_output_for_setup_and_check_never_contains_key(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    key_file = tmp_path / "caller.key"
    assert _setup(tmp_path, "--key-file", str(key_file), "--json") == 0
    captured = capsys.readouterr()
    token = key_file.read_text(encoding="ascii").strip()
    assert token not in captured.out and token not in captured.err and "u8co_" not in captured.out
    doc = json.loads(captured.out.splitlines()[-1])
    assert doc["ok"] is True
    assert doc["url"] == "http://127.0.0.1:8080"
    assert doc["key_file"] == str(key_file)
    assert doc["accounts"] == ["801", "802"]
    assert all(row["level"] in ("ok", "warn", "fail") and row["text"] for row in doc["checks"])

    # 不用 --key-file 时，--json 在新建密钥时默认写入 DIR/app.key 并汇报路径，输出中绝不含密钥。
    dir_b = tmp_path / "b"
    dir_b.mkdir()
    _connect(dir_b, bridge.url)
    assert _setup(dir_b, "--json") == 0
    captured_b = capsys.readouterr()
    assert "u8co_" not in captured_b.out and "u8co_" not in captured_b.err
    doc_b = json.loads(captured_b.out.splitlines()[-1])
    app_key = dir_b / "app.key"
    assert doc_b["ok"] is True and doc_b["key_file"] == str(app_key)
    assert _mode(app_key) == 0o600 and app_key.read_text(encoding="ascii").strip().startswith("u8co_")
    # 重复运行不建新密钥：app.key 保留，key_file 为 null。
    assert _setup(dir_b, "--json") == 0
    doc_b2 = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert doc_b2["ok"] is True and doc_b2["key_file"] is None

    # --check --json
    assert _setup(tmp_path, "--check", "--json") == 0
    check_doc = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert check_doc["ok"] is True and check_doc["url"] == "http://127.0.0.1:8080" and check_doc["key_file"] is None
    assert check_doc["accounts"] == ["801", "802"]


def test_compose_template_mentions_override_and_upgrade():
    header = "\n".join(COMPOSE_YML.splitlines()[:5])
    assert "compose.override.yml" in header
    assert "u8co upgrade" in header


@pytest.mark.parametrize(
    ("options", "wanted"),
    [
        (("--pair", "192.0.2.10", "--connect", "a.u8co-connect"), "--connect"),
        (("--pair", "192.0.2.10", "--bridge-url", "http://192.0.2.10:18089/u8co"), "--bridge-url"),
        (("--pair", "192.0.2.10", "--bridge-secret-file", "s"), "--bridge-secret-file"),
        (("--pair", "192.0.2.10", "--pair-code", CODE_SHOWN, "--pair-code-file", "f"), "--pair-code-file"),
        (("--pair-code", CODE_SHOWN), "--pair"),
        (("--pair-code-file", "f"), "--pair"),
        (("--key-file", "k", "--no-key"), "--no-key"),
        (("--tls-cert", "a.crt"), "--tls-key"),
        (("--tls-key", "a.key"), "--tls-cert"),
        (("--tls-pfx-password-file", "p"), "--tls-pfx"),
        (("--tls-self-signed", "a.example.com", "--no-tls"), "不能同时使用"),
        (("--tls-pfx", "a.pfx", "--tls-self-signed", "a.example.com"), "不能同时使用"),
        (("--tls-cert", "a.crt", "--tls-key", "a.key", "--no-tls"), "不能同时使用"),
        (("--check", "--pair", "192.0.2.10"), "--check"),
        (("--check", "--no-tls"), "--check"),
        (("--check", "--key-file", "k"), "--check"),
    ],
)
def test_refused_option_combinations(tmp_path, capsys, options, wanted):
    assert _setup(tmp_path, *options) == 1
    assert wanted in capsys.readouterr().err and not (tmp_path / ".env").exists()


def test_repairing_preserves_existing_accounts_and_notes_unenabled(tmp_path, bridge, capsys):
    secret = tmp_path / "old.secret"
    secret.write_text(SECRET + "\n", encoding="ascii")
    opts = ("--bridge-url", bridge.url, "--bridge-secret-file", str(secret), "--accounts", "801", "--readonly-accounts", "801")
    assert _setup(tmp_path, *opts) == 0
    capsys.readouterr()

    new_secret = "cd" * 32
    server = PairServer(PeerConfig(CODE_SHOWN, bridge.url, new_secret, ("801", "802"), ()))
    server.start()
    try:
        # 已有部署重新配对：只更新地址和共享密钥，保留原账套与只读设置，并提示未启用的账套。
        _setup(tmp_path, "--pair", server.address, "--pair-code", CODE_SHOWN)
        out = capsys.readouterr().out
        assert _env(tmp_path)["U8CO_ACCOUNTS"] == "801"
        assert _env(tmp_path)["U8CO_READONLY_ACCOUNTS"] == "801"
        assert (tmp_path / "secrets/bridge.secret").read_text(encoding="ascii").strip() == new_secret
        assert "802" in out and "当前未启用" in out

        # JSON 模式同样汇报一条 ok 检查项，不启用 802。
        _setup(tmp_path, "--pair", server.address, "--pair-code", CODE_SHOWN, "--json")
        doc = json.loads(capsys.readouterr().out.splitlines()[-1])
        assert doc["accounts"] == ["801"]
        assert any(row["level"] == "ok" and "802" in row["text"] and "当前未启用" in row["text"] for row in doc["checks"])

        # 连接文件重导也遵守同一规则；显式给 --accounts / --readonly-accounts 时才修改。
        conn_path = tmp_path / "updated.u8co-connect"
        cf.write(str(conn_path), cf.Connection(bridge.url, SECRET, ("801", "802"), ()))
        assert _setup(tmp_path, "--connect", str(conn_path)) == 0
        assert _env(tmp_path)["U8CO_ACCOUNTS"] == "801" and _env(tmp_path)["U8CO_READONLY_ACCOUNTS"] == "801"
        assert _setup(tmp_path, "--connect", str(conn_path), "--accounts", "801,802", "--readonly-accounts", "none") == 0
        assert _env(tmp_path)["U8CO_ACCOUNTS"] == "801,802" and _env(tmp_path)["U8CO_READONLY_ACCOUNTS"] == ""
    finally:
        server.close()
        capsys.readouterr()


@pytest.mark.parametrize("rel", [".env", "compose.yml", "secrets/bridge.secret", "keys/u8co-keys.json"])
def test_key_file_refuses_managed_paths_before_writing(tmp_path, bridge, capsys, rel):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--key-file", str(tmp_path / rel)) == 1
    assert "托管路径" in capsys.readouterr().err
    assert not (tmp_path / ".env").exists() and not (tmp_path / "keys").exists()


def test_key_file_refuses_existing_file_before_writing(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    existing = tmp_path / "existing.key"
    existing.write_text("keep\n", encoding="ascii")
    assert _setup(tmp_path, "--key-file", str(existing)) == 1
    assert "已存在" in capsys.readouterr().err
    assert existing.read_text(encoding="ascii") == "keep\n"
    assert not (tmp_path / ".env").exists() and not (tmp_path / "keys").exists()


def test_json_new_key_refuses_overwriting_existing_app_key(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--json") == 0
    first = (tmp_path / "app.key").read_text(encoding="ascii")
    capsys.readouterr()
    assert _setup(tmp_path, "--key-name", "extra", "--json") == 1
    doc = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert doc["ok"] is False and any("已存在" in row["text"] for row in doc["checks"])
    assert (tmp_path / "app.key").read_text(encoding="ascii") == first
    names = [row["name"] for row in json.loads((tmp_path / "keys/u8co-keys.json").read_text(encoding="utf-8"))["keys"]]
    assert names == ["app"]


def test_failed_key_delivery_leaves_no_registered_key_or_empty_file(tmp_path, bridge, monkeypatch, capsys):
    site = tmp_path / "site"
    site.mkdir()
    _connect(site, bridge.url)
    locked = tmp_path / "locked"
    locked.mkdir()
    locked.chmod(0o555)
    try:
        key_file = locked / "app.key"
        assert _setup(site, "--key-file", str(key_file)) == 1
        assert not (site / ".env").exists() and not (site / "keys/u8co-keys.json").exists()
        locked.chmod(0o755)
        assert _setup(site, "--key-file", str(key_file)) == 0
        assert key_file.read_text(encoding="ascii").strip().startswith("u8co_")
    finally:
        locked.chmod(0o755)

    # 注册密钥失败时，已独占创建的空密钥文件须被删除。
    site_b = tmp_path / "site_b"
    site_b.mkdir()
    _connect(site_b, bridge.url)
    out_key = site_b / "app.key"
    monkeypatch.setattr(keys_cli, "run", lambda *_a, **_k: (_ for _ in ()).throw(KeyFileError("写入失败")))
    assert _setup(site_b, "--key-file", str(out_key)) == 1
    assert not out_key.exists()
    capsys.readouterr()


def test_delete_connect_file_failure_is_reported_in_json_and_text(tmp_path, bridge, monkeypatch, capsys):
    connect = _connect(tmp_path, bridge.url)
    real_unlink = os.unlink

    def refuse_connect(path, *args, **kwargs):
        if os.path.abspath(str(path)) == str(connect):
            raise PermissionError(errno.EROFS, "只读文件系统", str(path))
        return real_unlink(path, *args, **kwargs)

    monkeypatch.setattr(os, "unlink", refuse_connect)
    assert _setup(tmp_path, "--delete-connect-file", "--json") == 0
    doc = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert any(row["level"] == "warn" and str(connect) in row["text"] and "只读文件系统" in row["text"] for row in doc["checks"])

    assert _setup(tmp_path, "--connect", str(connect), "--delete-connect-file") == 0
    out = capsys.readouterr().out
    assert f"[警告] 未能删除连接文件 {connect}" in out and "只读文件系统" in out


def test_pair_missing_code_requires_option_non_interactive_and_hides_prompt(tmp_path, monkeypatch, capsys):
    server = _pair_server("http://192.0.2.10:18089/u8co", accounts=("801",), read_only=())
    try:
        assert _setup(tmp_path, "--pair", server.address) == 1
        assert "--pair-code" in capsys.readouterr().err

        prompted: list[str] = []
        monkeypatch.setattr(sys.stdin, "isatty", lambda: True, raising=False)
        monkeypatch.setattr(builtins, "input", lambda _p: pytest.fail("配对码不得回显提问"))
        monkeypatch.setattr(getpass, "getpass", lambda prompt: prompted.append(prompt) or CODE_SHOWN)
        cli.main(["setup", "--dir", str(tmp_path), "--runtime", "native", "--pair", server.address])
        assert len(prompted) == 1 and "配对码" in prompted[0]
        assert _env(tmp_path)["U8CO_ACCOUNTS"] == "801"
    finally:
        server.close()
        capsys.readouterr()


def test_rerun_keeps_events_service_disabled(tmp_path, bridge, owners):
    """事件服务已停用（.env 没有 profile、保留配置）时，再次运行 setup 不重新启用。"""
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, runtime="compose")
    events = tmp_path / "events"
    events.mkdir(exist_ok=True)
    (events / "config.json").write_text('{"publisher": {"kind": "redis"}}', encoding="utf-8")
    _setup(tmp_path, "--listen", "127.0.0.1:9090", runtime="compose")
    assert "COMPOSE_PROFILES" not in _env(tmp_path)
