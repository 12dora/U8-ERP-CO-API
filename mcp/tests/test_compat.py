"""兼容性自检路由：compat/status 不注入登录、compat/check 照常注入；路由目录和工具说明。"""

from __future__ import annotations

import os
import unittest
from unittest import mock

from u8co_mcp.tools import NO_LOGIN_ROUTES, load_guide, load_routes, route_entry, route_names, tool_list

from tests.support import BASE, PASSWORD, env, make_app


class CompatTests(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.dict(os.environ, env(), clear=False)
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_status_is_a_login_free_post(self):
        app, send = make_app()
        send.add("POST", "/v1/co/compat/status", body={"ok": True, "summary": "ok"})
        result = app.call("u8_read", {"route": "compat/status"})
        self.assertFalse(result["isError"])
        self.assertEqual(result["structuredContent"]["summary"], "ok")
        call = send.calls[0]
        self.assertEqual(call.method, "POST")
        self.assertEqual(call.url, BASE + "/v1/co/compat/status")
        self.assertEqual(call.body(), {})
        self.assertEqual(call.query, {})
        self.assertNotIn(PASSWORD.encode("utf-8"), call.data)

    def test_status_passes_detail_through_without_credentials(self):
        app, send = make_app()
        send.add("POST", "/v1/co/compat/status", body={"ok": True})
        app.call("u8_read", {"route": "compat/status", "body": {"detail": True}})
        self.assertEqual(send.calls[0].body(), {"detail": True})

    def test_status_body_is_validated_locally_with_zero_sends(self):
        app, send = make_app()
        for body in (
            {"password": "x"},
            {"PassWord": "x"},
            {"acc": "802"},
            {"operator": "op002"},
            {"detail": True, "password": "x"},
            {"password_enc": "x"},
            {"other": 1},
        ):
            with self.subTest(body=body):
                result = app.call("u8_read", {"route": "compat/status", "body": body})
                self.assertTrue(result["isError"])
                self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments")
        self.assertEqual(send.calls, [])

    def test_status_detail_must_be_a_boolean(self):
        app, send = make_app()
        for body in ({"detail": "yes"}, {"detail": 1}, {"detail": None}, {"detail": [True]}):
            with self.subTest(body=body):
                result = app.call("u8_read", {"route": "compat/status", "body": body})
                self.assertTrue(result["isError"])
                self.assertEqual(result["structuredContent"]["error"]["field"], "detail")
        self.assertEqual(send.calls, [])

    def test_status_does_not_need_a_u8_password(self):
        # 不登录，所以没有口令也能查（口令只在注入登录时才读）。
        app, send = make_app()
        send.add("POST", "/v1/co/compat/status", body={"ok": True})
        os.environ.pop("U8CO_MCP_PASSWORD", None)
        result = app.call("u8_read", {"route": "compat/status"})
        self.assertFalse(result["isError"])
        refused = app.call("u8_read", {"route": "compat/check"})
        self.assertTrue(refused["isError"])
        self.assertEqual(len(send.calls), 1)

    def test_check_injects_the_login_like_other_reads(self):
        app, send = make_app()
        send.add("POST", "/v1/co/compat/check", body={"ok": True, "summary": "no_baseline"})
        result = app.call("u8_read", {"route": "compat/check"})
        self.assertFalse(result["isError"])
        body = send.calls[0].body()
        self.assertEqual((body["acc"], body["operator"], body["password"]), ("801", "op001", PASSWORD))
        self.assertEqual(send.calls[0].query, {"compact": ["true"]})

    def test_check_refuses_a_login_in_the_body(self):
        app, send = make_app()
        result = app.call("u8_read", {"route": "compat/check", "body": {"acc": "802"}})
        self.assertTrue(result["isError"])
        self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments")
        self.assertEqual(send.calls, [])

    def test_api_errors_come_back_as_tool_errors(self):
        app, send = make_app()
        error = {"code": "unavailable", "message": "x", "retryable": True}
        send.add("POST", "/v1/co/compat/status", status=503, body={"error": error})
        result = app.call("u8_read", {"route": "compat/status"})
        self.assertTrue(result["isError"])
        self.assertEqual(result["structuredContent"]["status"], 503)
        self.assertEqual(result["structuredContent"]["error"]["code"], "unavailable")


class CatalogTests(unittest.TestCase):
    def test_guide_mentions_both_routes(self):
        guide = load_guide()
        self.assertIn("compat/status", guide)
        self.assertIn("compat/check", guide)
        self.assertLessEqual(len(guide.encode("utf-8")), 3072)

    def test_both_routes_are_read_routes(self):
        self.assertEqual(NO_LOGIN_ROUTES, ("compat/status",))
        reads = route_names("read")
        self.assertIn("compat/status", reads)
        self.assertIn("compat/check", reads)
        self.assertEqual(route_entry("compat/status")["access"], "read")
        self.assertEqual(route_entry("compat/check")["access"], "read")
        names = [item["route"] for item in load_routes()]
        self.assertEqual(names, sorted(names))

    def test_read_tool_lists_them_and_says_status_has_no_login(self):
        read = next(tool for tool in tool_list(read_only=True) if tool["name"] == "u8_read")
        self.assertIn("compat/status", read["inputSchema"]["properties"]["route"]["enum"])
        self.assertIn("compat/check", read["inputSchema"]["properties"]["route"]["enum"])
        self.assertIn("compat/status", read["description"])


if __name__ == "__main__":
    unittest.main()
