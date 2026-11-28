"""通用报表工具 u8_report_uap：列出、本地参数检查、转给 API 的请求体、错误结果和读取超时。HTTP 层用假的发送器。"""

from __future__ import annotations

import os
import unittest
from unittest import mock

from u8co_mcp.http import UAP_RUN_TIMEOUT, Api
from u8co_mcp.report_uap import NAME, RUN_LIMIT
from u8co_mcp.tools import tool_list

from tests.support import BASE, PASSWORD, FakeSend, env, make_app

_REPORT = "SA[__]示例报表"


class _Case(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.dict(os.environ, env(), clear=False)
        patcher.start()
        self.addCleanup(patcher.stop)


class ToolTests(unittest.TestCase):
    def test_one_tool_in_both_modes_and_it_says_low_frequency(self):
        for read_only in (True, False):
            tools = [tool for tool in tool_list(read_only) if tool["name"] == NAME]
            self.assertEqual(len(tools), 1)
            self.assertIn("低频", tools[0]["description"])
            self.assertIn("reports/*", tools[0]["description"])
            self.assertTrue(tools[0]["annotations"]["readOnlyHint"])
            schema = tools[0]["inputSchema"]
            self.assertEqual(schema["properties"]["action"]["enum"], ["catalog", "describe", "run"])
            self.assertEqual(schema["required"], ["action"])


class CallTests(_Case):
    def _ok(self, args: dict, route: str) -> dict:
        app, send = make_app()
        send.add("POST", "/v1/co/" + route, body={"ok": True, "next": None})
        result = app.call(NAME, args)
        self.assertFalse(result["isError"], result["structuredContent"])
        self.assertEqual(result["structuredContent"], {"ok": True, "next": None})
        call = send.calls[0]
        self.assertEqual(call.url, BASE + "/v1/co/" + route)
        self.assertEqual(call.query, {})
        body = call.body()
        self.assertEqual((body["acc"], body["operator"], body["password"]), ("801", "op001", PASSWORD))
        self.assertNotIn("action", body)
        return {k: v for k, v in body.items() if k not in ("acc", "operator", "password")}

    def test_catalog(self):
        body = self._ok({"action": "catalog", "sub": "SA", "q": "明细", "limit": 20}, "reports/uap/catalog")
        self.assertEqual(body, {"year": "2026", "date": "2026-06-01", "sub": "SA", "q": "明细", "limit": 20})

    def test_describe(self):
        body = self._ok({"action": "describe", "report": _REPORT, "view": "v1"}, "reports/uap/describe")
        self.assertEqual((body["report"], body["view"]), (_REPORT, "v1"))
        self.assertNotIn("limit", body)

    def test_run_forwards_filters_and_uses_a_small_default_page(self):
        filters = {"dDate": ["2026-08-01", "2026-08-31"], "state": ["甲", "乙"], "n": 3}
        body = self._ok({"action": "run", "report": _REPORT, "filters": filters}, "reports/uap/run")
        self.assertEqual(body["filters"], filters)
        self.assertEqual(body["limit"], RUN_LIMIT)
        args = {"action": "run", "report": _REPORT, "after": "c1", "limit": 500, "year": "2025", "date": "2025-12-31"}
        body = self._ok(args, "reports/uap/run")
        self.assertEqual((body["limit"], body["after"], body["year"], body["date"]), (500, "c1", "2025", "2025-12-31"))

    def test_bad_arguments_send_nothing(self):
        app, send = make_app()
        for args, field in (
            ({"action": "describe"}, "report"),
            ({"action": "run"}, "report"),
            ({"action": "catalog", "report": _REPORT}, "report"),
            ({"action": "describe", "report": _REPORT, "filters": {}}, "filters"),
            ({"action": "run", "report": _REPORT, "sub": "SA"}, "sub"),
        ):
            with self.subTest(args=args):
                result = app.call(NAME, args)
                self.assertTrue(result["isError"])
                error = result["structuredContent"]["error"]
                self.assertEqual((error["code"], error["field"]), ("bad_arguments", field))
        for args in (
            {},
            {"action": "export"},
            {"action": "run", "report": _REPORT, "limit": 1001},
            {"action": "run", "report": _REPORT, "filters": []},
            {"action": "run", "report": _REPORT, "password": "x"},
        ):
            with self.subTest(args=args):
                result = app.call(NAME, args)
                self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments")
        self.assertEqual(send.calls, [])

    def test_api_errors_keep_code_and_retry_after(self):
        app, send = make_app()
        error = {"code": "rate_limited", "message": "请求过于频繁", "retryable": True}
        send.add("POST", "/v1/co/reports/uap/run", status=429, body={"error": error}, headers={"retry-after": "12"})
        result = app.call(NAME, {"action": "run", "report": _REPORT})
        self.assertTrue(result["isError"])
        out = result["structuredContent"]
        self.assertEqual((out["status"], out["error"]["code"], out["retry_after"]), (429, "rate_limited", 12))


class TimeoutTests(unittest.TestCase):
    def _timeouts(self, normal: float) -> list[float]:
        seen: list[float] = []
        fake = FakeSend()
        for name in ("run", "describe"):
            fake.add("POST", "/v1/co/reports/uap/" + name)

        def send(method, url, headers, data, timeout):
            seen.append(timeout)
            return fake(method, url, headers, data, timeout)

        tokens = mock.Mock(**{"token.return_value": "t", "user.return_value": "", "refreshable": False})
        api = Api(BASE, normal, send, tokens)
        for name in ("run", "describe"):
            api.request("POST", "/v1/co/reports/uap/" + name, {})
        return seen

    def test_run_waits_longer_than_the_api(self):
        self.assertEqual(self._timeouts(90), [UAP_RUN_TIMEOUT, 90])
        self.assertEqual(self._timeouts(300), [300, 300])
        self.assertGreater(UAP_RUN_TIMEOUT, 150)


if __name__ == "__main__":
    unittest.main()
