"""命令行 stats usage、stats candidates：GET + Bearer 令牌调 API 服务。只监听 127.0.0.1。"""

from __future__ import annotations

import contextlib
import io
import json
import os
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from unittest import mock

from co.client.u8co_cli import _parser, main

_TOKEN = "header.payload.signature"


class _Api:
    """假 API：记下路径和 Authorization，按给定状态回一个 JSON。"""

    def __init__(self, status: int = 200, body: dict | None = None) -> None:
        self.status = status
        self.body = body if body is not None else {"ok": True, "items": []}
        self.seen: list[tuple[str, str]] = []

    def __enter__(self) -> _Api:
        api = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self) -> None:  # noqa: N802
                api.seen.append((self.path, self.headers.get("Authorization", "")))
                raw = json.dumps(api.body).encode("utf-8")
                self.send_response(api.status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            def log_message(self, *_args: object) -> None:
                return

        self._server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self._server.server_address[1]}"
        threading.Thread(target=self._server.serve_forever, daemon=True).start()
        return self

    def __exit__(self, *_exc: object) -> None:
        self._server.shutdown()
        self._server.server_close()


def _run(argv: list[str], env: dict[str, str]) -> tuple[int, str, str]:
    out, err = io.StringIO(), io.StringIO()
    clean = {key: value for key, value in os.environ.items() if not key.startswith("U8CO_")}
    with mock.patch.dict(os.environ, {**clean, **env}, clear=True):
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = main(argv)
    return code, out.getvalue(), err.getvalue()


class StatsCliTests(unittest.TestCase):
    def test_usage_sends_the_query_and_the_token(self) -> None:
        with _Api() as api:
            argv = ["stats", "usage", "--from", "2026-09-01", "--to", "2026-09-30", "--group-by", "caller"]
            argv += ["--endpoint", "co:vouchers/load"]
            code, out, _err = _run(argv, {"U8CO_API_URL": api.url, "U8CO_API_TOKEN": _TOKEN})
        self.assertEqual(code, 0)
        self.assertTrue(json.loads(out)["ok"])
        path, auth = api.seen[0]
        self.assertEqual(
            path,
            "/v1/co/stats/usage?from=2026-09-01&to=2026-09-30&group_by=caller&endpoint=co%3Avouchers%2Fload",
        )
        self.assertEqual(auth, f"Bearer {_TOKEN}")

    def test_candidates_reads_the_token_file(self) -> None:
        with _Api() as api, tempfile.TemporaryDirectory() as folder:
            token = Path(folder) / "token"
            token.write_text(_TOKEN + "\n", encoding="utf-8")
            token.chmod(0o600)
            argv = ["stats", "candidates", "--api-url", api.url, "--token-file", str(token), "--days", "7"]
            code, _out, _err = _run(argv, {})
        self.assertEqual(code, 0)
        self.assertEqual(api.seen[0], ("/v1/co/stats/candidates?days=7", f"Bearer {_TOKEN}"))

    def test_api_errors_are_printed_without_the_token(self) -> None:
        body = {"error": {"code": "forbidden", "message": "无权查询调用统计"}}
        with _Api(403, body) as api:
            env = {"U8CO_API_URL": api.url, "U8CO_API_TOKEN": _TOKEN}
            code, _out, err = _run(["stats", "usage"], env)
        self.assertEqual(code, 1)
        self.assertIn("forbidden: 无权查询调用统计", err)
        self.assertNotIn(_TOKEN, err)
        self.assertEqual(api.seen[0][0], "/v1/co/stats/usage")

    def test_plain_http_is_loopback_only(self) -> None:
        env = {"U8CO_API_URL": "http://u8co.example.com", "U8CO_API_TOKEN": _TOKEN}
        with self.assertRaises(SystemExit):
            _run(["stats", "usage"], env)

    def test_bad_api_urls_are_rejected(self) -> None:
        urls = (
            "https://:pw@u8co.example.com",
            "https://@u8co.example.com",
            "https://u8co.example.com:99999",
            "https://u8co.example.com:abc",
            "https://u8co.example.com:0",
            "https://[::1",
        )
        for url in urls:
            with self.subTest(url=url):
                with self.assertRaises(SystemExit) as caught:
                    _run(["stats", "usage"], {"U8CO_API_URL": url, "U8CO_API_TOKEN": _TOKEN})
                self.assertIn("API 地址必须是", str(caught.exception))

    def test_token_file_errors_name_the_token_file(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            token = Path(folder) / "token"
            env = {"U8CO_API_URL": "https://u8co.example.com", "U8CO_API_TOKEN_FILE": str(token)}
            with self.assertRaises(SystemExit) as missing:
                _run(["stats", "usage"], env)
            token.write_text(_TOKEN, encoding="utf-8")
            token.chmod(0o640)
            with self.assertRaises(SystemExit) as wide:
                _run(["stats", "usage"], env)
        for caught in (missing, wide):
            self.assertIn("访问令牌文件", str(caught.exception))
            self.assertNotIn("服务密钥", str(caught.exception))

    def test_token_cannot_be_an_argument(self) -> None:
        for argv in (["stats", "usage", "--token", _TOKEN], ["stats", "usage", f"--token={_TOKEN}"]):
            with self.assertRaises(SystemExit) as caught:
                _run(argv, {})
            self.assertNotIn(_TOKEN, str(caught.exception))

    def test_parser_has_no_account_or_password_arguments(self) -> None:
        parsed = _parser().parse_args(["stats", "usage"])
        self.assertEqual((parsed.command, parsed.stats_command), ("stats", "usage"))
        self.assertFalse(hasattr(parsed, "acc"))


if __name__ == "__main__":
    unittest.main()
