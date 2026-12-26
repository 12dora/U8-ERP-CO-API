"""u8co-api setup 的事件 HTTP 推送：生成、切换、检查。"""

from __future__ import annotations

import base64
import builtins
import getpass
import json
import os
import sys
from pathlib import Path

import pytest
from tests.test_setup import _checked, _connect, _env, _mode, _setup, owners, published_image  # noqa: F401  # 复用夹具
from u8co_api import cli, setup_dir

from setup_support import SECRET, FakeBridge

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")
# 文档保留地址：setup 和 --check 都不应该访问它。
URL = "https://192.0.2.20:8443/hooks/u8co?token=t-1"


@pytest.fixture
def bridge():
    server = FakeBridge()
    yield server
    server.close()


@pytest.fixture
def operator(tmp_path) -> tuple[str, ...]:
    password = tmp_path / "password"
    password.write_text("pw-1\n")
    return ("--events-operator", "801:op001", "--events-password-file", str(password))


def _config(root: Path) -> dict:
    return json.loads((root / "events" / "config.json").read_text(encoding="utf-8"))


def _secret(root: Path) -> str:
    return (root / "events" / "push.secret").read_text(encoding="ascii")


def test_push_setup_writes_the_settings_and_one_secret(tmp_path, bridge, owners, operator, capsys):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, "--events-push-url", URL, *operator, runtime="compose")
    out = capsys.readouterr().out
    config = _config(tmp_path)
    assert config["publisher"] == {"kind": "http"} and "redis" not in config
    assert config["push"] == {"url": URL, "secret_file": "/etc/u8co-events/push.secret"}
    secret = _secret(tmp_path)
    assert secret.startswith("whsec_") and len(base64.b64decode(secret.strip()[6:], validate=True)) == 32
    path = tmp_path / "events" / "push.secret"
    assert _mode(path) == 0o400 and owners[str(path)][0] == setup_dir.SERVICE_UID
    assert _env(tmp_path)["COMPOSE_PROFILES"] == "events"
    assert "events/push.secret" in out and secret.strip() not in out and "token=" not in out

    before = (tmp_path / "events" / "config.json").read_bytes(), (tmp_path / ".env").read_bytes()
    _setup(tmp_path, runtime="compose")
    _setup(tmp_path, "--events", runtime="compose")
    assert ((tmp_path / "events" / "config.json").read_bytes(), (tmp_path / ".env").read_bytes()) == before
    assert _secret(tmp_path) == secret


def test_switching_from_redis_keeps_other_settings(tmp_path, bridge, owners, operator):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, "--events", *operator, runtime="compose")
    assert _env(tmp_path)["COMPOSE_PROFILES"] == "events,events-redis"
    assert not (tmp_path / "events" / "push.secret").exists()

    env = (tmp_path / ".env").read_text(encoding="utf-8")
    env = env.replace("COMPOSE_PROFILES=events,events-redis", "COMPOSE_PROFILES=extra,events,events-redis,more")
    (tmp_path / ".env").write_text(env, encoding="utf-8")
    config = _config(tmp_path)
    config["publisher"] = {"kind": "redis", "batch": 20}
    (tmp_path / "events" / "config.json").write_text(json.dumps(config))
    kept = "whsec_" + base64.b64encode(b"k" * 24).decode("ascii") + "\n"
    (tmp_path / "events" / "push.secret").write_text(kept, encoding="ascii")

    _setup(tmp_path, "--events-push-url", URL, runtime="compose")
    merged = _config(tmp_path)
    assert merged["publisher"] == {"kind": "http"} and merged["redis"] == config["redis"]
    assert merged["accounts"] == config["accounts"] and merged["push"]["url"] == URL
    assert _env(tmp_path)["COMPOSE_PROFILES"] == "extra,events,more"
    assert _secret(tmp_path) == kept and _mode(tmp_path / "events" / "push.secret") == 0o400


def test_a_custom_secret_file_is_left_alone(tmp_path, bridge, operator):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", URL, *operator) == 0
    config = _config(tmp_path)
    own = str(tmp_path / "events" / "own.secret")
    assert config["push"]["secret_file"] == str(tmp_path / "events" / "push.secret")
    config["push"]["secret_file"] = own
    (tmp_path / "events" / "config.json").write_text(json.dumps(config))
    (tmp_path / "events" / "push.secret").unlink()
    _setup(tmp_path, "--events-push-url", "http://192.0.2.21/u8co")
    assert _config(tmp_path)["push"] == {"url": "http://192.0.2.21/u8co", "secret_file": own}
    assert not (tmp_path / "events" / "push.secret").exists()


@pytest.mark.parametrize(
    "url",
    ["", "ftp://app.example.com/x", "app.example.com/x", "http:///x", "https://u:p@app.example.com/x",
     "https://app.example.com/x#a", "http://app.example.com:0/x", "http://app.example.com/a b",
     "https://app.example.com/x#", "https://app.example.com/推送"],
)
def test_a_bad_push_url_is_refused_before_writing(tmp_path, bridge, operator, capsys, url):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", url, *operator) == 1
    error = capsys.readouterr().err
    assert "推送" in error or "--events-push-url" in error
    assert not (tmp_path / ".env").exists() and not (tmp_path / "events").exists()


def test_a_push_url_needs_operators_on_a_new_setup(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", URL) == 1
    assert "--events-operator" in capsys.readouterr().err


@pytest.mark.parametrize(("answer", "kind"), [("", None), ("http://192.0.2.20/u8co", "http")])
def test_interactive_events_ask_for_the_push_address(tmp_path, bridge, monkeypatch, answer, kind):
    asked: list[str] = []
    answers = {"推送地址": answer, "事件服务操作员": "op001", "删除": "n", "名称": "-"}

    def reply(prompt: str) -> str:
        asked.append(prompt)
        return next((value for key, value in answers.items() if key in prompt), "")

    monkeypatch.setattr(builtins, "input", reply)
    monkeypatch.setattr(getpass, "getpass", lambda prompt: SECRET if "密钥" in prompt else "pw-1")
    monkeypatch.setattr(sys.stdin, "isatty", lambda: True, raising=False)
    base = ["setup", "--dir", str(tmp_path), "--runtime", "native", "--bridge-url", bridge.url]
    assert cli.main([*base, "--accounts", "801", "--events"]) == 0
    assert any("回车用 Redis" in prompt for prompt in asked)
    assert _config(tmp_path).get("publisher", {}).get("kind") == kind
    assert ("redis" in _config(tmp_path)) == (kind is None)
    asked.clear()
    assert cli.main(["setup", "--dir", str(tmp_path), "--runtime", "native"]) == 0
    assert asked == []


def test_check_covers_the_push_address_and_secret(tmp_path, bridge, operator, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", URL, *operator) == 0
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys)
    assert code == 0 and "事件推送地址写法正确" in out and "验签密钥可用" in out

    path = tmp_path / "events" / "push.secret"
    for name in ("events/push.secret", "events/operator-801.json", "secrets/bridge.secret"):
        (tmp_path / name).chmod(0o440)
        code, out = _checked(tmp_path, capsys)
        assert code == 1 and f"[失败] {name} 对其他账户开放" in out
        (tmp_path / name).chmod(0o400)
    path.chmod(0o600)
    for text in ("whsec_%%%", "whsec_" + base64.b64encode(b"k" * 23).decode("ascii"), "k" * 44):
        path.write_text(text, encoding="ascii")
        code, out = _checked(tmp_path, capsys)
        assert code == 1 and "格式无效" in out and text not in out
    path.unlink()
    config = _config(tmp_path)
    config["push"]["url"] = "ftp://app.example.com/x"
    (tmp_path / "events" / "config.json").write_text(json.dumps(config))
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "push.url" in out and "不存在" in out


def test_compose_check_wants_the_service_account_on_the_secret(tmp_path, bridge, owners, operator, capsys):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, "--events-push-url", URL, *operator, runtime="compose")
    capsys.readouterr()
    cli.main(["setup", "--dir", str(tmp_path), "--runtime", "compose", "--non-interactive", "--check"])
    # 夹具只记下改属主，磁盘上的属主仍是运行用例的账户。
    if os.getuid() != setup_dir.SERVICE_UID:
        assert "[失败] 服务账户无法读取 events/push.secret" in capsys.readouterr().out


def test_check_follows_the_paths_in_the_events_config(tmp_path, bridge, operator, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", URL, *operator) == 0
    config = _config(tmp_path)
    events = tmp_path / "events"
    (events / "sub").mkdir()
    for name, source in (("bridge.secret", tmp_path / "secrets" / "bridge.secret"),
                         ("sub/operator-801.json", events / "operator-801.json")):
        (events / name).write_bytes(source.read_bytes())
        (events / name).chmod(0o644)
    config["bridge"]["secret_file"] = f" {events}/bridge.secret "
    config["accounts"][0]["operator_file"] = str(events / "sub" / "operator-801.json")
    config["push"]["ca_file"] = str(events / "ca.pem")
    (events / "config.json").write_text(json.dumps(config))
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "[失败] events/bridge.secret 对其他账户开放" in out
    assert "[失败] events/sub/operator-801.json 对其他账户开放" in out and "push.ca_file" in out


def test_compose_check_reads_a_secret_path_like_the_service(tmp_path, bridge, owners, operator, capsys):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, "--events-push-url", URL, *operator, runtime="compose")
    config = _config(tmp_path)
    config["push"]["secret_file"] = " /etc/u8co-events/gone.secret"
    (tmp_path / "events" / "config.json").write_text(json.dumps(config))
    capsys.readouterr()
    cli.main(["setup", "--dir", str(tmp_path), "--runtime", "compose", "--non-interactive", "--check"])
    assert "[失败] 事件推送的验签密钥 /etc/u8co-events/gone.secret 不存在" in capsys.readouterr().out


def test_native_check_wants_a_secret_the_service_account_can_read(
    tmp_path, bridge, operator, monkeypatch, capsys
):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", URL, *operator) == 0
    capsys.readouterr()
    monkeypatch.setattr(setup_dir, "euid", lambda: 0)
    code, out = _checked(tmp_path, capsys, "--owner", str(os.getuid() + 1))
    assert code == 1 and "[失败] 服务账户无法读取 events/push.secret" in out
    # 以 root 运行而没给 --owner：认不出服务账户，只看权限位。
    code, out = _checked(tmp_path, capsys)
    assert code == 0 and "验签密钥可用" in out


def test_push_files_must_be_in_the_managed_directory(tmp_path, bridge, operator, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--events-push-url", URL, *operator) == 0
    config = _config(tmp_path)
    config["push"]["ca_file"] = "/etc/ssl/own-ca.pem"
    (tmp_path / "events" / "config.json").write_text(json.dumps(config))
    capsys.readouterr()
    assert _setup(tmp_path) == 1
    assert "push.ca_file=/etc/ssl/own-ca.pem" in capsys.readouterr().err
