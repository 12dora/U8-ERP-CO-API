"""u8co-api status 子命令与 setup_plan 监听端口沿用测试。"""

from __future__ import annotations

import argparse
import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest
from u8co_api import cli, setup_plan, status_cli
from u8co_api.setup_ask import Asker
from u8co_api.setup_dir import COMPOSE, NATIVE, SetupError


class _HealthServer:
    def __init__(self, status: int, body: bytes) -> None:
        self.status = status
        self.body = body
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args) -> None:
                pass

            def do_GET(self) -> None:
                self.send_response(owner.status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(owner.body)))
                self.end_headers()
                self.wfile.write(owner.body)

        self._server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        threading.Thread(target=self._server.serve_forever, args=(0.05,), daemon=True).start()

    @property
    def port(self) -> int:
        return int(self._server.server_address[1])

    def close(self) -> None:
        self._server.shutdown()
        self._server.server_close()


def test_status_cli_healthy_text_and_json(monkeypatch, capsys):
    payload = {"ok": True, "version": "0.7.0", "configured": True, "bridge": "ok"}
    server = _HealthServer(200, json.dumps(payload).encode("utf-8"))
    try:
        monkeypatch.setenv("U8CO_API_HOST", "0.0.0.0")
        monkeypatch.setenv("U8CO_API_PORT", str(server.port))
        monkeypatch.setenv("U8CO_PUBLISH", f"127.0.0.1:{server.port}")
        monkeypatch.delenv("U8CO_TLS_CERT_FILE", raising=False)

        assert cli.main(["status"]) == 0
        out = capsys.readouterr().out
        assert "版本：0.7.0" in out
        assert f"接口地址：http://127.0.0.1:{server.port}" in out
        assert "服务状态：正常" in out
        assert "U8 连接服务：正常" in out

        assert cli.main(["status", "--json"]) == 0
        doc = json.loads(capsys.readouterr().out)
        assert doc["ok"] is True
        assert doc["version"] == "0.7.0"
        assert doc["url"] == f"http://127.0.0.1:{server.port}"
        assert doc["configured"] is True
        assert doc["bridge"] == "ok"
        assert doc["healthz"] == payload
    finally:
        server.close()


def test_status_cli_unconfigured_returns_1(capsys):
    payload = {"ok": True, "version": "0.7.0", "configured": False}
    server = _HealthServer(200, json.dumps(payload).encode("utf-8"))
    try:
        env = {"U8CO_API_HOST": "127.0.0.1", "U8CO_API_PORT": str(server.port)}
        assert status_cli.run(env, as_json=True) == 1
        doc = json.loads(capsys.readouterr().out)
        assert doc["ok"] is False
        assert doc["configured"] is False
        assert doc["error"]["code"] == "unconfigured"
    finally:
        server.close()


def test_status_cli_unreachable_and_http_error(capsys):
    server = _HealthServer(503, b'{"ok":false}')
    port = server.port
    try:
        env = {"U8CO_API_PORT": str(port), "U8CO_VERSION": "0.7.0", "U8CO_TLS_CERT_FILE": ""}
        assert status_cli.run(env, as_json=True) == 1
        doc = json.loads(capsys.readouterr().out)
        assert doc["ok"] is False
        assert doc["version"] == "0.7.0"
        assert doc["error"]["code"] == "unhealthy"
    finally:
        server.close()

    # 服务关闭后端口不可达。
    assert status_cli.run({"U8CO_API_PORT": str(port)}, as_json=True) == 1
    doc2 = json.loads(capsys.readouterr().out)
    assert doc2["ok"] is False
    assert doc2["error"]["code"] == "unhealthy"


def test_status_cli_https_url_and_usage_error():
    env = {"U8CO_PUBLISH": "0.0.0.0:8443", "U8CO_TLS_CERT_FILE": "/config/server.crt"}
    assert status_cli._display_url(env) == "https://0.0.0.0:8443"
    with pytest.raises(SystemExit) as exc:
        cli.main(["status", "--unknown"])
    assert exc.value.code == 2


def test_parse_listen_keeps_default_port_and_supports_ipv6():
    assert setup_plan.parse_listen("0.0.0.0", 9000) == ("0.0.0.0", 9000)
    assert setup_plan.parse_listen("127.0.0.1", 9000) == ("127.0.0.1", 9000)
    assert setup_plan.parse_listen("localhost", 9000) == ("127.0.0.1", 9000)
    assert setup_plan.parse_listen("::", 9000) == ("::", 9000)
    assert setup_plan.parse_listen("[::1]", 9000) == ("::1", 9000)
    assert setup_plan.parse_listen("0.0.0.0:8443", 9000) == ("0.0.0.0", 8443)
    assert setup_plan.parse_listen("[::]:8443", 9000) == ("::", 8443)
    with pytest.raises(SetupError):
        setup_plan.parse_listen("0.0.0.0:0", 9000)
    with pytest.raises(SetupError):
        setup_plan.parse_listen("bad host", 9000)


def test_listen_keeps_current_port_when_ip_only():
    asker = Asker(False)
    args_ip = argparse.Namespace(listen="0.0.0.0")
    args_port = argparse.Namespace(listen="0.0.0.0:8443")
    env_compose = {"U8CO_PUBLISH": "127.0.0.1:9001"}
    env_native = {"U8CO_API_HOST": "127.0.0.1", "U8CO_API_PORT": "9002"}

    assert setup_plan._listen(args_ip, env_compose, COMPOSE, asker) == ("0.0.0.0", 9001)
    assert setup_plan._listen(args_port, env_compose, COMPOSE, asker) == ("0.0.0.0", 8443)
    assert setup_plan._listen(args_ip, env_native, NATIVE, asker) == ("0.0.0.0", 9002)
    assert setup_plan._listen(args_ip, {}, COMPOSE, asker) == ("0.0.0.0", 8080)
