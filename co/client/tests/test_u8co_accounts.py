"""测试账套维护客户端与命令行（accounts copy/refresh/delete/cleanup/adopt/list/job）：仅经 u8co-api + Bearer 令牌调用，绝不直连桥。"""

from __future__ import annotations

import contextlib
import io
import json
import os
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from unittest import mock

from co.client.u8co_accounts import ACCOUNT_DRY_RUN_TIMEOUT, AccountCopySpec, U8CoAccountsApiClient
from co.client.u8co_cli import _parser, main
from co.client.u8co_client import U8CoClient

_TOKEN = "header.payload.signature"


class _FakeApi:
    """假 u8co-api：记下方法、路径、Authorization 头和 JSON 正文。"""

    def __init__(self, reply: dict[str, Any] | None = None, status: int = 200) -> None:
        self.reply = reply if reply is not None else {"ok": True}
        self.status = status
        self.seen: list[tuple[str, str, str, dict[str, Any] | None]] = []

    def __enter__(self) -> _FakeApi:
        api = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self) -> None:  # noqa: N802
                api.seen.append(("GET", self.path, self.headers.get("Authorization", ""), None))
                self._respond()

            def do_POST(self) -> None:  # noqa: N802
                length = int(self.headers.get("Content-Length", "0"))
                raw = self.rfile.read(length) if length else b"{}"
                api.seen.append(("POST", self.path, self.headers.get("Authorization", ""), json.loads(raw.decode("utf-8"))))
                self._respond()

            def _respond(self) -> None:
                data = json.dumps(api.reply).encode("utf-8")
                self.send_response(api.status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def log_message(self, *_args: object) -> None:
                return

        self._server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self._server.server_address[1]}"
        threading.Thread(target=self._server.serve_forever, daemon=True).start()
        return self

    def __exit__(self, *_exc: object) -> None:
        self._server.shutdown()
        self._server.server_close()


class AccountsApiClientTests(unittest.TestCase):
    def test_bridge_client_does_not_expose_direct_account_ops(self) -> None:
        for attr in ("account_copy", "account_refresh", "account_delete", "account_cleanup", "account_adopt", "account_list"):
            self.assertFalse(hasattr(U8CoClient, attr))

    def test_all_routes_go_through_api_with_bearer_token(self) -> None:
        with _FakeApi() as api:
            client = U8CoAccountsApiClient(api.url, _TOKEN, timeout=5)
            client.account_copy(
                AccountCopySpec(source="801", target="802", name="【测试】802 示例公司", dry_run=True, keep_operators=["op001"])
            )
            client.account_refresh("802", dry_run=False, keep_operators=["op002"])
            client.account_delete("802", dry_run=True)
            client.account_cleanup("copy_802_20261215120000_abcd1234", dry_run=True)
            client.account_adopt("802", "801", "802")
            client.account_list()
            client.account_job("copy_802_20261215120000_abcd1234")

        self.assertEqual(
            [(m, p) for m, p, _a, _b in api.seen],
            [
                ("POST", "/v1/co/accounts/copy?dry_run=true"),
                ("POST", "/v1/co/accounts/refresh"),
                ("POST", "/v1/co/accounts/delete?dry_run=true"),
                ("POST", "/v1/co/accounts/cleanup?dry_run=true"),
                ("POST", "/v1/co/accounts/adopt"),
                ("GET", "/v1/co/accounts/list"),
                ("GET", "/v1/co/accounts/jobs/copy_802_20261215120000_abcd1234"),
            ],
        )
        for _m, _p, auth, _b in api.seen:
            self.assertEqual(auth, f"Bearer {_TOKEN}")
        self.assertEqual(
            api.seen[0][3],
            {"source": "801", "target": "802", "name": "【测试】802 示例公司", "keep_operators": ["op001"]},
        )
        self.assertEqual(api.seen[3][3], {"job_id": "copy_802_20261215120000_abcd1234"})

    def test_local_validation_rejects_bad_arguments(self) -> None:
        client = U8CoAccountsApiClient("http://127.0.0.1:9", _TOKEN, timeout=1)
        with self.assertRaises(ValueError):
            client.account_copy(AccountCopySpec(source="801", target="801"))
        with self.assertRaises(ValueError):
            client.account_copy(AccountCopySpec(source="80", target="802"))
        with self.assertRaises(ValueError):
            client.account_adopt("802", "801", "803")
        with self.assertRaises(ValueError):
            client.account_cleanup("bad")
        with self.assertRaises(ValueError):
            client.account_job("bad")
        with self.assertRaises(ValueError):
            client.account_refresh("802", keep_operators=["bad op"])

    def test_wait_polls_until_terminal(self) -> None:
        client = U8CoAccountsApiClient("http://127.0.0.1:9", _TOKEN, timeout=1)
        states = iter(
            [
                {"ok": True, "id": "copy_802_20261215120000_abcd1234", "status": "running"},
                {"ok": True, "id": "copy_802_20261215120000_abcd1234", "status": "succeeded"},
            ]
        )
        with mock.patch.object(client, "account_job", side_effect=lambda _jid: next(states)):
            final = client.account_wait("copy_802_20261215120000_abcd1234", timeout=5.0, poll_interval=0.05)
        self.assertEqual(final["status"], "succeeded")

    def test_dry_run_uses_extended_timeout_aligned_with_api(self) -> None:
        client = U8CoAccountsApiClient("http://127.0.0.1:9", _TOKEN, timeout=120.0)
        seen_timeouts: list[float] = []

        def fake_request(ep: Any, _method: str, _target: str, _payload: Any = None) -> dict[str, Any]:
            seen_timeouts.append(ep.timeout)
            return {"ok": True}

        with mock.patch("co.client.u8co_accounts.api_request", side_effect=fake_request):
            client.account_copy(AccountCopySpec(source="801", target="802", dry_run=False))
            client.account_copy(AccountCopySpec(source="801", target="802", dry_run=True))
            client.account_refresh("802", dry_run=True)
            client.account_delete("802", dry_run=True)
            client.account_cleanup("copy_802_20261215120000_abcd1234", dry_run=True)

        self.assertEqual(seen_timeouts[0], 120.0)
        for timeout in seen_timeouts[1:]:
            self.assertGreater(timeout, ACCOUNT_DRY_RUN_TIMEOUT)

        api_client_file = Path(__file__).resolve().parents[3] / "api" / "u8co_api" / "co_client.py"
        if api_client_file.is_file():
            text = api_client_file.read_text(encoding="utf-8")
            self.assertIn(f"ACCOUNT_DRY_RUN_TIMEOUT = {ACCOUNT_DRY_RUN_TIMEOUT}", text)


class AccountsCliTests(unittest.TestCase):
    def test_cli_uses_api_url_not_bridge_secret_and_supports_cleanup(self) -> None:
        parsed = _parser().parse_args(
            ["accounts", "cleanup", "--api-url", "http://127.0.0.1:8080", "--job-id", "copy_802_20261215120000_abcd1234", "--dry-run"]
        )
        self.assertEqual((parsed.command, parsed.accounts_command, parsed.dry_run), ("accounts", "cleanup", True))
        self.assertFalse(hasattr(parsed, "base_url"))
        self.assertFalse(hasattr(parsed, "operator"))

    def test_cli_runs_through_api_without_reading_bridge_config(self) -> None:
        out, err = io.StringIO(), io.StringIO()
        reply = {"ok": True, "action": "cleanup", "target": "802", "job_id": "cleanup_802_20261215120500_ef012345", "status": "running"}
        with _FakeApi(reply) as api:
            env = {k: v for k, v in os.environ.items() if not k.startswith("U8CO_")}
            env.update({"U8CO_API_URL": api.url, "U8CO_API_TOKEN": _TOKEN})
            with (
                mock.patch.dict(os.environ, env, clear=True),
                mock.patch("co.client.u8co_cli.load_config", side_effect=AssertionError("不应读取桥配置")),
                contextlib.redirect_stdout(out),
                contextlib.redirect_stderr(err),
            ):
                code = main(["accounts", "cleanup", "--job-id", "copy_802_20261215120000_abcd1234"])
        self.assertEqual(code, 0, err.getvalue())
        self.assertEqual(json.loads(out.getvalue())["job_id"], "cleanup_802_20261215120500_ef012345")
        self.assertEqual(api.seen[0][:3], ("POST", "/v1/co/accounts/cleanup", f"Bearer {_TOKEN}"))


if __name__ == "__main__":
    unittest.main()
