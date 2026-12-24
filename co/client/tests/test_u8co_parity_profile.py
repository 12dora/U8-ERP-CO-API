"""账套设置指纹（meta/settings_fingerprint）、单据画像（meta/parity_profile）与 CLI 测试。只监听 127.0.0.1。"""

from __future__ import annotations

import contextlib
import io
import json
import tempfile
import threading
import unittest
from pathlib import Path
from typing import Any
from unittest import mock

from co.client.tests.test_u8co_update_close_gen import (
    _K_MAC,
    SECRET,
    _assert_signed,
    _Bridge,
    _Handler,
    _header,
    _run_main,
    _Running,
    make_call,
)
from co.client.u8co_cli import main
from co.client.u8co_client import SignedRequest, U8CoClient, sign
from co.client.u8co_parity_profile import (
    PARITY_PROFILE_ROUTES,
    SETTINGS_FINGERPRINT_PARTS,
    diff_profiles,
    parse_exclude_file,
)


def _sent(bridge: _Running) -> dict[str, Any]:
    return json.loads(bridge.capture["body"].decode("utf-8"))


class _GetHandler(_Handler):
    """GET 与 POST 同样记录请求（含查询串）并回 {"ok":true}。"""

    do_GET = _Handler.do_POST


class _GetBridge(_Bridge):
    def __init__(self) -> None:
        super().__init__()
        self.RequestHandlerClass = _GetHandler


class _RunningGet(_Running):
    def __init__(self) -> None:
        self.httpd = _GetBridge()
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)


class SettingsFingerprintWireTests(unittest.TestCase):
    def test_summary_and_detail_sign_query_string(self) -> None:
        with _RunningGet() as bridge:
            client = U8CoClient(bridge.base_url, SECRET, timeout=5)
            client.settings_fingerprint("801")
            cap1 = dict(bridge.capture)
            client.settings_fingerprint("802", {"detail": True, "part": "bank", "offset": 10, "limit": 50})
            cap2 = dict(bridge.capture)

        self.assertEqual(cap1["path"], "/u8co/v1/meta/settings_fingerprint?acc=801")
        self.assertEqual(cap1["body"], b"")
        sig1 = SignedRequest(
            "GET",
            cap1["path"],
            b"",
            _header(cap1["headers"], "X-U8co-Ts") or "",
            _header(cap1["headers"], "X-U8co-Nonce") or "",
        )
        self.assertEqual(_header(cap1["headers"], "X-U8co-Sig"), sign(_K_MAC, sig1))

        self.assertEqual(
            cap2["path"],
            "/u8co/v1/meta/settings_fingerprint?acc=802&detail=1&part=bank&offset=10&limit=50",
        )
        sig2 = SignedRequest(
            "GET",
            cap2["path"],
            b"",
            _header(cap2["headers"], "X-U8co-Ts") or "",
            _header(cap2["headers"], "X-U8co-Nonce") or "",
        )
        self.assertEqual(_header(cap2["headers"], "X-U8co-Sig"), sign(_K_MAC, sig2))

    def test_rejects_bad_args(self) -> None:
        client = U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=1)
        for acc, detail in (
            ("80", None),
            ("801", {"detail": True}),
            ("801", {"detail": True, "part": "bad-part"}),
            ("801", {"detail": True, "part": "bank", "offset": -1}),
            ("801", {"detail": True, "part": "bank", "limit": 0}),
            ("801", {"detail": True, "part": "bank", "limit": 1001}),
        ):
            with self.subTest(acc=acc, detail=detail), self.assertRaises(ValueError):
                client.settings_fingerprint(acc, detail)


class ParityProfileWireAndToolTests(unittest.TestCase):
    def test_parity_profile_wire_and_validation(self) -> None:
        with _Running() as bridge:
            U8CoClient(bridge.base_url, SECRET, timeout=5).parity_profile(
                make_call(),
                "invoice_from_dispatch",
                ("2026-01-01", "2026-06-30"),
                [10, 20, 10],
            )
            _assert_signed(self, bridge.capture)
            self.assertEqual(bridge.capture["path"], "/u8co/v1/meta/parity_profile")
            body = _sent(bridge)
            self.assertEqual(body["route"], "invoice_from_dispatch")
            self.assertEqual((body["date_from"], body["date_to"]), ("2026-01-01", "2026-06-30"))
            self.assertEqual(body["exclude_ids"], [10, 20])

        client = U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=1)
        with self.assertRaises(ValueError):
            client.parity_profile(make_call(), "other", ("2026-01-01", "2026-06-30"))
        with self.assertRaises(ValueError):
            client.parity_profile(make_call(), "dispatch_from_order", ("2026-06-30", "2026-01-01"))
        with self.assertRaises(ValueError):
            client.parity_profile(make_call(), "dispatch_from_order", ("2026-02-30", "2026-03-01"))
        with self.assertRaises(ValueError):
            client.parity_profile(make_call(), "dispatch_from_order", ("2026-01-01", "2026-06-30"), [0])

    def test_exclude_file_and_diff_profiles(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / "ids.txt"
            p.write_text("# comment\n501\n\n502 # inline\n501\n", encoding="utf-8")
            self.assertEqual(parse_exclude_file(str(p)), [501, 502])
            bad = Path(tmp) / "bad.txt"
            bad.write_text("abc\n", encoding="utf-8")
            with self.assertRaises(ValueError):
                parse_exclude_file(str(bad))

        old = {
            "route": "invoice_from_dispatch",
            "window": {"date_from": "2026-01-01", "date_to": "2026-03-31"},
            "n_docs": 100,
            "columns": {
                "head.bcredit": {"class": "copy", "counts": {"SAME": 100, "DIFF": 0, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 0}},
                "head.cdefine9": {"class": "unknown", "counts": {"SAME": 0, "DIFF": 0, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 100}},
            },
        }
        new = {
            "route": "invoice_from_dispatch",
            "window": {"date_from": "2026-04-01", "date_to": "2026-06-30"},
            "n_docs": 120,
            "columns": {
                "head.bcredit": {"class": "own", "counts": {"SAME": 0, "DIFF": 0, "TARGET_NULL": 60, "SOURCE_NULL": 60, "BOTH_NULL": 0}},
                "body.cnew": {"class": "copy", "counts": {"SAME": 120, "DIFF": 0, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 0}},
            },
        }
        text = diff_profiles(old, new)
        self.assertIn("分类变更（1 列）", text)
        self.assertIn("head.bcredit: copy -> own", text)
        self.assertIn("+ body.cnew: copy", text)
        self.assertIn("- head.cdefine9: unknown", text)
        self.assertIn("无分类或列变更", diff_profiles(old, old))
        self.assertIn("没有「停止照搬的列」清单", text)

    def test_diff_shows_skip_list_and_mixed_class(self) -> None:
        counts = {"SAME": 0, "DIFF": 0, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 0}
        old = {
            "route": "dispatch_from_order",
            "window": {"date_from": "2026-01-01", "date_to": "2026-03-31"},
            "n_docs": 100,
            "columns": {"head.caddcode": {"class": "mixed", "counts": counts}},
            "skipped": ["head.csysbarcode", "body.itb"],
        }
        new = {
            **old,
            "columns": {"head.caddcode": {"class": "own", "counts": counts}},
            "skipped": ["body.bgsp", "body.itb", "head.caddcode"],
        }
        text = diff_profiles(old, new)
        self.assertIn("head.caddcode: mixed -> own", text)
        self.assertIn("生效后停止照搬的列（3 列）：body.bgsp、body.itb、head.caddcode", text)
        self.assertIn("新增停止照搬：body.bgsp、head.caddcode", text)
        self.assertIn("恢复照搬：head.csysbarcode", text)
        same = diff_profiles(new, new)
        self.assertIn("无分类或列变更", same)
        self.assertIn("生效后停止照搬的列（3 列）", same)
        self.assertNotIn("恢复照搬", same)

    def test_fixture_mirror_consistency(self) -> None:
        fixture = json.loads((Path(__file__).parent / "fixtures" / "parity_sets.json").read_text(encoding="utf-8"))
        self.assertEqual(list(PARITY_PROFILE_ROUTES), fixture["parity_profile_routes"])
        self.assertEqual(list(SETTINGS_FINGERPRINT_PARTS), fixture["settings_fingerprint_parts"])


class SettingsFingerprintContractTests(unittest.TestCase):
    """明细响应的形状只有一份定义：fixtures/settings_fingerprint_detail.json。桥的源码、API 模型和 设置监视脚本 的解析都对着它测。"""

    _FIXTURE = Path(__file__).parent / "fixtures" / "settings_fingerprint_detail.json"
    _BRIDGE = Path(__file__).resolve().parents[2] / "bridge" / "src" / "SettingsFingerprintRoute.cs"

    def _doc(self) -> dict[str, Any]:
        return json.loads(self._FIXTURE.read_text(encoding="utf-8"))

    def test_every_page_has_exactly_the_contract_keys(self) -> None:
        doc = self._doc()
        keys = doc["detail_keys"]
        for name in ("scoped_page", "key_page", "schema_page"):
            page = doc[name]
            self.assertEqual(sorted(page), sorted(keys), name)
            self.assertEqual(len(page["columns"]), len(page["rows"][0]), name)
            self.assertIsInstance(page["key"], list)
            self.assertIsInstance(page["scope"], list)
        self.assertFalse(doc["schema_page"]["copyable"])
        self.assertEqual(doc["schema_page"]["replace"], "")
        self.assertEqual(doc["key_page"]["replace"], "key")
        self.assertEqual(doc["scoped_page"]["replace"], "scope")

    def test_bridge_detail_body_emits_the_contract_keys(self) -> None:
        import re

        source = self._BRIDGE.read_text(encoding="utf-8")
        start = source.index("DetailBody(string acc")
        body = source[start : source.index("static List<object> ScopeList", start)]
        emitted = re.findall(r'body\["([a-z_]+)"\]\s*=', body)
        self.assertEqual(sorted(emitted), sorted(self._doc()["detail_keys"]))

    def test_client_passes_detail_page_through_unchanged(self) -> None:
        page = self._doc()["scoped_page"]
        client = U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=1)
        with mock.patch.object(U8CoClient, "_call", return_value=page) as call:
            got = client.settings_fingerprint("801", {"detail": True, "part": "sa-field-exch", "offset": 0, "limit": 500})
        self.assertIs(got, page)
        self.assertEqual(
            call.call_args.args[:2],
            ("GET", "/v1/meta/settings_fingerprint?acc=801&detail=1&part=sa-field-exch&offset=0&limit=500"),
        )


class ParityProfileCliTests(unittest.TestCase):
    def test_diff_runs_offline_without_config_or_password(self) -> None:
        sample = {
            "route": "dispatch_from_order",
            "window": {"date_from": "2026-01-01", "date_to": "2026-06-30"},
            "n_docs": 50,
            "columns": {"head.ccuscode": {"class": "copy", "counts": {"SAME": 50, "DIFF": 0, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 0}}},
        }
        stdout = io.StringIO()
        with tempfile.TemporaryDirectory() as tmp:
            a = Path(tmp) / "a.json"
            b = Path(tmp) / "b.json"
            a.write_text(json.dumps(sample), encoding="utf-8")
            b.write_text(json.dumps(sample), encoding="utf-8")
            with (
                mock.patch("co.client.u8co_cli.load_config", side_effect=AssertionError("should not load config")),
                mock.patch("co.client.u8co_cli._password", side_effect=AssertionError("should not ask password")),
                contextlib.redirect_stdout(stdout),
            ):
                code = main(["parity-profile", "diff", str(a), str(b)])
        self.assertEqual(code, 0)
        self.assertIn("无分类或列变更", stdout.getvalue())

    def test_build_and_settings_fingerprint_cli(self) -> None:
        seen_build: list[tuple[str, tuple[str, str], list[int] | None]] = []

        def fake_build(
            _self: U8CoClient,
            _call: Any,
            route: str,
            window: tuple[str, str],
            exclude_ids: list[int] | None = None,
        ) -> dict[str, Any]:
            seen_build.append((route, window, exclude_ids))
            return {"ok": True, "route": route, "n_docs": 10, "columns": {}}

        with tempfile.TemporaryDirectory() as tmp:
            ex = Path(tmp) / "ex.txt"
            ex.write_text("501\n502\n", encoding="utf-8")
            argv = [
                "parity-profile",
                "build",
                "--base-url",
                "http://127.0.0.1/u8co",
                "--acc",
                "801",
                "--year",
                "2026",
                "--operator",
                "op001",
                "--date",
                "2026-06-30",
                "--route",
                "dispatch_from_order",
                "--from",
                "2026-01-01",
                "--to",
                "2026-06-30",
                "--exclude-file",
                str(ex),
            ]
            self.assertEqual(_run_main(argv, "parity_profile", fake_build), 0)
        self.assertEqual(seen_build, [("dispatch_from_order", ("2026-01-01", "2026-06-30"), [501, 502])])

        stdout = io.StringIO()
        seen_fp: list[tuple[str, dict[str, Any] | None]] = []

        def fake_fp(_self: U8CoClient, acc: str, detail: dict[str, Any] | None = None) -> dict[str, Any]:
            seen_fp.append((acc, detail))
            return {"ok": True, "acc": acc, "parts": []}

        with (
            mock.patch("co.client.u8co_cli._secret", return_value=SECRET),
            mock.patch("co.client.u8co_cli._password", side_effect=AssertionError("no password")),
            mock.patch("co.client.u8co_cli.U8CoClient.settings_fingerprint", fake_fp),
            contextlib.redirect_stdout(stdout),
        ):
            code = main(["settings-fingerprint", "--base-url", "http://127.0.0.1/u8co", "--acc", "801"])
        self.assertEqual(code, 0)
        self.assertEqual(seen_fp, [("801", None)])
