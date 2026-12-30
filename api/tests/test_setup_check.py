"""u8co-api setup --check：各种桥状态下的检查结果。"""

from __future__ import annotations

import json
import os
from pathlib import Path

import pytest
from tests.test_setup import _checked, _connect, _route, _setup
from u8co_api import setup_apply, setup_check

from setup_support import FakeBridge

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")


@pytest.fixture
def bridge():
    server = FakeBridge()
    yield server
    server.close()


def test_check_reads_only_and_reports(tmp_path, bridge, capsys):
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "先运行" in out and list(tmp_path.iterdir()) == []
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    password = tmp_path / "password"
    password.write_text("pw-1\n")
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys, "--login-test", "801:op001", "--password-file", str(password))
    assert code == 0 and "登录测试通过" in out and "账套 802 可用" in out
    bridge.login_ok = False
    code, out = _checked(tmp_path, capsys, "--login-test", "801:op001", "--password-file", str(password))
    assert code == 1 and "口令不正确" in out and "pw-1" not in out


@pytest.mark.parametrize(
    ("change", "wanted"),
    [
        ({"secret": "cd" * 32}, "允许名单"),
        ({"accounts": ("801",)}, "账套 802 未在 U8 连接服务中开放"),
        ({"skew": 600}, "超过 120 秒"),
    ],
)
def test_check_explains_bridge_refusals(tmp_path, bridge, capsys, change, wanted):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    capsys.readouterr()
    for name, value in change.items():
        setattr(bridge, name, value)
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and wanted in out


def test_check_before_the_first_login_is_only_a_warning(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    # 旧版桥不带 detail.reason，仍按原消息退回为警告。
    bridge.failure = setup_check.NO_CONNECTION
    assert _setup(tmp_path) == 0
    assert "[警告] 未核对账套名单" in capsys.readouterr().out
    # 新版桥带 detail.reason=no_connection，消息打乱仍识别为警告。
    bridge.failure = "打乱后的无连接提示"
    bridge.failure_detail = {"reason": "no_connection"}
    code, out = _checked(tmp_path, capsys)
    assert code == 0 and "[警告] 未核对账套名单（打乱后的无连接提示）" in out
    # 带了其他 reason 时不再按旧消息兜底。
    bridge.failure = setup_check.NO_CONNECTION
    bridge.failure_detail = {"reason": "other_reason"}
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "[失败] 无法读取账套清单:" in out
    bridge.failure_detail = None
    bridge.failure = "读取账套清单失败"
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "[失败] 无法读取账套清单: 读取账套清单失败" in out


def test_the_first_login_message_is_the_one_the_bridge_sends():
    source = Path(__file__).resolve().parents[2] / "co/bridge/src/AccConnStore.cs"
    body = source.read_text(encoding="utf-8-sig").partition(" ResolveSqlClient(")[2].partition("internal static")[0]
    assert f'"unavailable", "{setup_check.NO_CONNECTION}"' in body


@pytest.mark.parametrize(
    ("text", "wanted"),
    [
        (None, "不存在"),
        ("{", "不是合法的 JSON"),
        ('{"routes": [{"accounts": ["802"]}]}', "缺少: secret_file, url"),
    ],
)
def test_check_fails_on_a_routes_file_the_service_refuses(tmp_path, bridge, capsys, text, wanted):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path)
    _route(tmp_path, bridge, bridge.secret)
    path = tmp_path / "config/routes.json"
    path.unlink() if text is None else path.write_text(text, encoding="utf-8")
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "[失败] U8CO_BRIDGE_ROUTES_FILE" in out and wanted in out


def test_check_fails_on_a_routes_file_elsewhere(tmp_path, bridge, capsys):
    root = tmp_path / "site"
    root.mkdir()
    _connect(root, bridge.url)
    _setup(root)
    (tmp_path / "routes.json").write_text('{"routes": []}', encoding="utf-8")
    with open(root / ".env", "a", encoding="utf-8") as handle:
        handle.write(f"U8CO_BRIDGE_ROUTES_FILE={tmp_path}/routes.json\n")
    capsys.readouterr()
    code, out = _checked(root, capsys)
    assert code == 1 and "不在部署目录的 config/ 里" in out


def test_check_signs_a_request_to_a_default_bridge_without_accounts(tmp_path, bridge, capsys):
    other = FakeBridge()
    try:
        _connect(tmp_path, bridge.url)
        _setup(tmp_path)
        _route(tmp_path, other, other.secret)
        routes = tmp_path / "config/routes.json"
        routes.write_text(routes.read_text(encoding="utf-8").replace('["802"]', '["801", "802"]'), encoding="utf-8")
        capsys.readouterr()
        code, out = _checked(tmp_path, capsys)
        assert code == 0 and out.count("U8 连接服务接受本机的请求") == 2
        bridge.secret = "cd" * 32
        code, out = _checked(tmp_path, capsys)
        assert code == 1 and "U8 连接服务拒绝了请求" in out
    finally:
        other.close()


@pytest.mark.parametrize("name", ["write-policy.json", "u8co-trust.json"])
def test_check_validates_the_policy_and_trust_files(tmp_path, bridge, capsys, name):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path) == 0
    path = tmp_path / "config" / name
    path.write_text("{", encoding="utf-8")
    capsys.readouterr()
    code, out = _checked(tmp_path, capsys)
    assert code == 1 and "无效" in out
    path.unlink()
    # 已有部署缺的文件不重新生成：原来的策略可能更严。
    assert _setup(tmp_path) == 1 and not path.exists()
    assert f"{name} 不存在" in capsys.readouterr().out


def test_an_interrupted_first_setup_leaves_no_settings_without_files(tmp_path, bridge, monkeypatch):
    _connect(tmp_path, bridge.url)
    write = setup_apply.merge_env

    def stop(*_args):
        raise setup_apply.SetupError("磁盘已满")

    monkeypatch.setattr(setup_apply, "merge_env", stop)
    assert _setup(tmp_path) == 1
    assert not (tmp_path / ".env").exists()
    assert json.loads((tmp_path / "config/write-policy.json").read_text(encoding="utf-8"))["unlisted"] == "allow"
    monkeypatch.setattr(setup_apply, "merge_env", write)
    assert _setup(tmp_path) == 0 and (tmp_path / "config/u8co-trust.json").exists()


def test_check_unreachable_bridge(tmp_path, capsys):
    server = FakeBridge()
    _connect(tmp_path, server.url)
    server.close()
    assert _setup(tmp_path) == 1
    assert "无法连接 U8 连接服务" in capsys.readouterr().out
