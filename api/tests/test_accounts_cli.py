"""命令 u8co-api accounts：按当前配置查询账套名称、分流桥分组、输出格式与错误处理。"""

from __future__ import annotations

import json
import os
from pathlib import Path

import pytest
from setup_support import SECRET, FakeBridge
from u8co_api import accounts_cli, cli
from u8co_api.co_client import CoBridge

_ENV = (
    "U8CO_ENABLED",
    "U8CO_ACCOUNTS",
    "U8CO_BRIDGE_URL",
    "U8CO_BRIDGE_SECRET_FILE",
    "U8CO_BRIDGE_ROUTES_FILE",
    "U8CO_RUNTIME_ROOT",
    "U8CO_READONLY_ACCOUNTS",
    "U8CO_READONLY_EXCEPTIONS",
    "U8CO_TRUST_FILE",
    "U8CO_KEYS_FILE",
    "U8CO_OIDC_ISSUER",
)


def _write_secret(path: Path, secret: str = SECRET) -> str:
    path.write_text(secret + "\n", encoding="ascii")
    if os.name != "nt":
        path.chmod(0o600)
    return str(path)


@pytest.fixture
def clean_env(monkeypatch: pytest.MonkeyPatch) -> None:
    for name in _ENV:
        monkeypatch.delenv(name, raising=False)


def _configure(monkeypatch: pytest.MonkeyPatch, tmp_path: Path, bridge: FakeBridge, accounts: str = "802,801") -> None:
    secret_file = _write_secret(tmp_path / "bridge.secret", bridge.secret)
    monkeypatch.setenv("U8CO_BRIDGE_URL", bridge.url)
    monkeypatch.setenv("U8CO_BRIDGE_SECRET_FILE", secret_file)
    monkeypatch.setenv("U8CO_ACCOUNTS", accounts)


def _run_json(capsys, *args: str, code: int = 0) -> dict:
    capsys.readouterr()
    assert cli.main(["accounts", *args, "--json"]) == code
    captured = capsys.readouterr()
    assert captured.out.isascii() and captured.out.count("\n") == 1
    assert SECRET not in captured.out and SECRET not in captured.err
    return json.loads(captured.out)


def _bridge(accounts=("801", "802"), names: dict[str, str] | None = None, secret: str = SECRET) -> FakeBridge:
    server = FakeBridge(accounts=accounts, secret=secret)
    server.names = dict(names or {})
    return server


def test_json_and_text_output_sorted(clean_env, tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys) -> None:
    bridge = _bridge(accounts=("801", "802", "803"), names={"801": "示例账套A", "802": "示例账套B", "803": "示例账套C"})
    try:
        _configure(monkeypatch, tmp_path, bridge, accounts="802,801")
        data = _run_json(capsys)
        assert data == {"ok": True, "accounts": [{"acc": "801", "name": "示例账套A"}, {"acc": "802", "name": "示例账套B"}]}
        capsys.readouterr()
        assert cli.main(["accounts"]) == 0
        assert capsys.readouterr().out == "801 示例账套A\n802 示例账套B\n"
    finally:
        bridge.close()


def test_empty_accounts_returns_empty_list(clean_env, tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys) -> None:
    bridge = FakeBridge()
    try:
        _configure(monkeypatch, tmp_path, bridge, accounts="")
        assert _run_json(capsys) == {"ok": True, "accounts": []}
        capsys.readouterr()
        assert cli.main(["accounts"]) == 0
        assert capsys.readouterr().out == "暂无账套。\n"
    finally:
        bridge.close()


def test_routes_group_by_bridge_and_merge_sorted(clean_env, tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys) -> None:
    other_secret = "cd" * 32
    default_bridge = _bridge(accounts=("801", "803"), names={"801": "示例账套A", "803": "示例账套C"})
    routed_bridge = _bridge(accounts=("802",), secret=other_secret, names={"802": "示例账套B"})
    try:
        _configure(monkeypatch, tmp_path, default_bridge, accounts="803,802,801")
        routed_secret_file = _write_secret(tmp_path / "routed.secret", other_secret)
        routes_file = tmp_path / "routes.json"
        routes_file.write_text(
            json.dumps({"routes": [{"accounts": ["802"], "url": routed_bridge.url, "secret_file": routed_secret_file}]}),
            encoding="utf-8",
        )
        monkeypatch.setenv("U8CO_BRIDGE_ROUTES_FILE", str(routes_file))
        data = _run_json(capsys)
        assert data == {
            "ok": True,
            "accounts": [
                {"acc": "801", "name": "示例账套A"},
                {"acc": "802", "name": "示例账套B"},
                {"acc": "803", "name": "示例账套C"},
            ],
        }
        assert other_secret not in json.dumps(data)
    finally:
        default_bridge.close()
        routed_bridge.close()


def test_uses_short_timeout(clean_env, tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys) -> None:
    seen: list[float | None] = []
    original = CoBridge.account_sets

    def spy(self, accounts: list[str], timeout: float | None = None):
        seen.append(timeout)
        return original(self, accounts, timeout=timeout)

    monkeypatch.setattr(CoBridge, "account_sets", spy)
    bridge = _bridge(accounts=("801",), names={"801": "示例账套A"})
    try:
        _configure(monkeypatch, tmp_path, bridge, accounts="801")
        assert _run_json(capsys)["ok"] is True
        assert seen == [10.0] and accounts_cli.ACCOUNTS_TIMEOUT == 10.0
    finally:
        bridge.close()


def test_errors_and_exit_codes(clean_env, tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys) -> None:
    assert _run_json(capsys, "--unknown", code=2)["error"]["code"] == "usage"
    assert _run_json(capsys, code=1)["error"]["code"] == "unavailable"

    monkeypatch.setenv("U8CO_ACCOUNTS", "bad")
    assert _run_json(capsys, code=1)["error"]["code"] == "config_invalid"

    bridge = FakeBridge(accounts=("801",))
    try:
        _configure(monkeypatch, tmp_path, bridge, accounts="801")
        monkeypatch.setenv("U8CO_ENABLED", "false")
        assert _run_json(capsys, code=1)["error"]["code"] == "unavailable"
        monkeypatch.delenv("U8CO_ENABLED")

        bridge.failure = "读取账套清单失败"
        err = _run_json(capsys, code=1)
        assert err == {"ok": False, "error": {"code": "unavailable", "message": "读取账套清单失败"}}

        capsys.readouterr()
        assert cli.main(["accounts"]) == 1
        captured = capsys.readouterr()
        assert "读取账套清单失败" in captured.err and SECRET not in captured.err

        bridge.failure = ""
        bridge.secret = "ef" * 32
        auth_err = _run_json(capsys, code=1)
        assert auth_err["ok"] is False and auth_err["error"]["code"] == "unavailable"
        assert "ef" * 32 not in json.dumps(auth_err)
    finally:
        bridge.close()
