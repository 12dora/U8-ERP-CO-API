"""托管方式（incoming）的通用读取：经身份绑定服务（person_proxy）以调用者本人在指定账套绑定的 U8 操作员执行。

身份绑定服务和 API 都用假的发送器代替，不连任何服务。"""

from __future__ import annotations

import datetime as dt
import json
import os
import tempfile
import unittest
from pathlib import Path

from u8co_mcp import report_uap
from u8co_mcp.app import App
from u8co_mcp.app_errors import UnknownTool
from u8co_mcp.auth import with_incoming
from u8co_mcp.config import ConfigError, parse_config
from u8co_mcp.http import UAP_RUN_TIMEOUT, TransportError
from u8co_mcp.protocol import Protocol
from u8co_mcp.tools import tool_list

from tests.support import BASE, FakeSend, config_dict
from tests.test_mgmt import jwt

PROXY_URL = "https://u8a.example.com/v1/bindings/as-person"
PROXY_PATH = "/v1/bindings/as-person"
PROXY_TOKEN = "proxy-service-token-0123456789abcdef"
CALLER = jwt({"sub": "3f2b8c1e-5d4a-4b6c-9e7f-0a1b2c3d4e5f"})
OTHER = jwt({"sub": "0b7c4d2e-1a2b-4c3d-8e9f-001122334455"})
MGMT_CALLER = jwt({"sub": "3f2b8c1e-5d4a-4b6c-9e7f-0a1b2c3d4e5f", "u8co_mgmt": True})
READS = ("u8_describe", "u8_read", "u8_resolve", report_uap.NAME)
META = {
    "ok": True,
    "kinds": [{"name": "sale_order", "title": "销售订单", "writable": {"create": {"head": {"exact": ["ccuscode"]}}}}],
    "archives": [{"name": "customer", "key": "cCusCode"}],
    "gl": {"required_head": ["sign"]},
    "field_refs": {"ccuscode": "customer"},
    "gl_field_refs": {"account": "account"},
}
FIELDS = {"ok": True, "type": "sale_order", "head": [{"name": "ccuscode", "label": "客户编码", "type": "string"}]}


class ReadCase(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        self.token_file = self.dir / "proxy-token"
        self.token_file.write_text(PROXY_TOKEN + "\n", encoding="utf-8")
        os.chmod(self.token_file, 0o600)

    def config(self, accounts=("801", "802"), **over) -> dict:
        proxy = {"url": PROXY_URL, "token_file": str(self.token_file)}
        if accounts:
            proxy["accounts"] = list(accounts)
        # u8 段（不带口令）照样可以写；托管方式从不用它登录。
        data = config_dict(token={"type": "incoming"}, read_only=True, person_proxy=proxy)
        data.update(over)
        return data

    def app(self, accounts=("801", "802"), **over) -> tuple[App, FakeSend]:
        send = FakeSend()
        return App(parse_config(self.config(accounts, **over)), send, today=lambda: dt.date(2026, 6, 1)), send

    def call(self, app: App, name: str, args: dict, token: str = CALLER) -> dict:
        with with_incoming(token):
            return app.call(name, args)

    def tools(self, app: App, token: str = CALLER) -> dict:
        with with_incoming(token):
            return {t["name"]: t for t in app.list_tools()}

    def error(self, result: dict) -> dict:
        self.assertTrue(result["isError"], result)
        return result["structuredContent"]["error"]


class ListingTests(ReadCase):
    def test_no_accounts_only_guide(self):
        app, _ = self.app(accounts=())
        self.assertEqual(set(self.tools(app)), {"u8_guide"})

    def test_one_account_acc_optional(self):
        app, _ = self.app(accounts=("801",))
        tools = self.tools(app)
        self.assertEqual(list(tools), ["u8_guide", "u8_describe", "u8_read", "u8_resolve", report_uap.NAME])
        self.assertNotIn("acc", tools["u8_guide"]["inputSchema"]["properties"])
        for name in READS:
            schema = tools[name]["inputSchema"]
            self.assertEqual(schema["properties"]["acc"]["enum"], ["801"])
            self.assertIn("缺省 801", schema["properties"]["acc"]["description"])
            self.assertNotIn("acc", schema.get("required", []))
            self.assertNotIn("as", schema["properties"])

    def test_two_accounts_acc_required(self):
        app, _ = self.app()
        tools = self.tools(app)
        for name in READS:
            schema = tools[name]["inputSchema"]
            self.assertEqual(schema["properties"]["acc"]["enum"], ["801", "802"])
            # u8_describe 的目录和路由结构不分账套：acc 总可省略，只有查字段时要。
            self.assertEqual("acc" in schema.get("required", []), name != "u8_describe", name)
            self.assertNotIn("as", schema["properties"])
        self.assertIn("查字段", tools["u8_describe"]["inputSchema"]["properties"]["acc"]["description"])
        self.assertEqual(tools["u8_read"]["inputSchema"]["required"], ["route", "acc"])

    def test_shared_schemas_not_mutated(self):
        app, _ = self.app()
        self.tools(app)
        for tool in tool_list(True):
            self.assertNotIn("acc", tool["inputSchema"]["properties"], tool["name"])

    def test_writes_absent_and_unknown(self):
        for read_only in (True, False):
            app, send = self.app(read_only=read_only)
            tools = self.tools(app)
            self.assertNotIn("u8_write", tools)
            self.assertNotIn("u8_idempotency_get", tools)
            for name, args in (
                ("u8_write", {"route": "vouchers/create", "body": {}, "acc": "801"}),
                ("u8_idempotency_get", {"route": "vouchers/create", "key": "k", "acc": "801"}),
            ):
                with self.subTest(name=name), self.assertRaises(UnknownTool):
                    self.call(app, name, args)
            self.assertEqual(send.calls, [])

    def test_mgmt_tools_still_follow_claim(self):
        app, _ = self.app(mgmt={"accounts": [{"acc": "801"}]})
        self.assertIn("u8_mgmt_pnl", self.tools(app, MGMT_CALLER))
        self.assertNotIn("u8_mgmt_pnl", self.tools(app, CALLER))
        self.assertIn("u8_read", self.tools(app, CALLER))


class ArgumentTests(ReadCase):
    def test_acc_required_with_two_accounts(self):
        app, send = self.app()
        for args in ({"route": "archives/get", "body": {}}, {"route": "archives/get", "acc": "803"}):
            with self.subTest(args=args):
                self.assertEqual(self.error(self.call(app, "u8_read", args))["code"], "bad_arguments")
        self.assertEqual(send.calls, [])

    def test_acc_defaults_to_only_account(self):
        app, send = self.app(accounts=("801",))
        send.add("POST", PROXY_PATH, body={"ok": True, "data": {"ok": True}})
        self.assertFalse(self.call(app, "u8_read", {"route": "archives/get", "body": {"archive": "customer"}})["isError"])
        self.assertEqual(send.calls[0].body()["acc"], "801")

    def test_login_keys_refused_locally(self):
        app, send = self.app()
        for key in ("acc", "operator", "password", "Password", "password_enc", "logins", "accs"):
            with self.subTest(key=key):
                args = {"route": "archives/get", "acc": "801", "body": {key: "x"}}
                error = self.error(self.call(app, "u8_read", args))
                self.assertEqual(error["code"], "bad_arguments")
        self.assertEqual(send.calls, [])


class RequestTests(ReadCase):
    def test_read_request_shape(self):
        app, send = self.app()
        send.add("POST", PROXY_PATH, body={"ok": True, "data": {"ok": True, "head": {"ccode": "DEMO-001"}}})
        args = {"route": "gl/vouchers/load", "acc": "802", "body": {"id": 5}, "fields": "head.ccode"}
        result = self.call(app, "u8_read", args)
        self.assertFalse(result["isError"], result)
        self.assertEqual(result["structuredContent"], {"ok": True, "head": {"ccode": "DEMO-001"}})
        self.assertEqual(len(send.calls), 1)
        call = send.calls[0]
        self.assertEqual((call.method, call.url), ("POST", PROXY_URL))
        self.assertEqual(call.headers["Authorization"], "Bearer " + PROXY_TOKEN)
        self.assertEqual(call.headers["X-U8co-Caller-Token"], CALLER)
        expected = {
            "acc": "802",
            "route": "gl/vouchers/load",
            "body": {"id": 5},
            "query": {"fields": "head.ccode", "compact": "true"},
        }
        self.assertEqual(call.body(), expected)
        for word in (b"password", b"operator", b"op001", b"logins", b"date"):
            self.assertNotIn(word, call.data)

    def test_query_omitted_when_empty(self):
        app, send = self.app()
        send.add("POST", PROXY_PATH, body={"ok": True, "data": {"ok": True}})
        self.call(app, "u8_read", {"route": "archives/get", "acc": "801", "compact": False})
        self.assertEqual(send.calls[0].body(), {"acc": "801", "route": "archives/get", "body": {}})

    def test_resolve_and_report_uap_routes(self):
        app, send = self.app()
        send.add("POST", PROXY_PATH, body={"ok": True, "data": {"ok": True}})
        items = [{"archive": "customer", "q": "示例标题"}]
        self.call(app, "u8_resolve", {"items": items, "limit": 3, "acc": "801"})
        self.assertEqual(
            send.calls[-1].body(), {"acc": "801", "route": "archives/resolve", "body": {"items": items, "limit": 3}}
        )
        self.call(app, report_uap.NAME, {"action": "catalog", "sub": "GL", "acc": "802"})
        self.assertEqual(send.calls[-1].body(), {"acc": "802", "route": "reports/uap/catalog", "body": {"sub": "GL"}})
        error = self.error(self.call(app, report_uap.NAME, {"action": "run", "acc": "802"}))
        self.assertEqual((error["code"], error["field"]), ("bad_arguments", "report"))
        self.assertEqual(len(send.calls), 2)

    def test_no_login_routes_go_to_api_with_caller_token(self):
        app, send = self.app()
        send.add("GET", "/v1/co/health", body={"ok": True})
        send.add("POST", "/v1/co/compat/status", body={"ok": True})
        self.assertFalse(self.call(app, "u8_read", {"route": "health", "acc": "801"})["isError"])
        args = {"route": "compat/status", "acc": "801", "body": {"detail": True}}
        self.assertFalse(self.call(app, "u8_read", args)["isError"])
        self.assertEqual([c.url for c in send.calls], [BASE + "/v1/co/health", BASE + "/v1/co/compat/status"])
        self.assertTrue(all(c.headers["Authorization"] == "Bearer " + CALLER for c in send.calls))
        self.assertEqual(send.calls[1].body(), {"detail": True})

    def test_uap_run_timeout(self):
        # 通用报表运行要等桥较久：经身份绑定服务时读超时也不低于 UAP_RUN_TIMEOUT，其余路由用配置的超时。
        send, seen = FakeSend(), []

        def recording(method, url, headers, data, timeout):
            seen.append((json.loads(data)["route"], timeout))
            return send(method, url, headers, data, timeout)

        app = App(parse_config(self.config()), recording, today=lambda: dt.date(2026, 6, 1))
        send.add("POST", PROXY_PATH, body={"ok": True, "data": {"ok": True}})
        self.call(app, report_uap.NAME, {"action": "run", "report": "示例标题", "acc": "801"})
        self.call(app, "u8_read", {"route": "reports/uap/run", "acc": "801", "body": {"report": "示例标题"}})
        self.call(app, report_uap.NAME, {"action": "catalog", "acc": "801"})
        expected = [("reports/uap/run", UAP_RUN_TIMEOUT), ("reports/uap/run", UAP_RUN_TIMEOUT)]
        self.assertEqual(seen, [*expected, ("reports/uap/catalog", 90.0)])
        self.assertGreaterEqual(UAP_RUN_TIMEOUT, 180.0)

    def test_caller_token_per_request(self):
        app, send = self.app()
        send.add("POST", PROXY_PATH, body={"ok": True, "data": {"ok": True}})
        self.call(app, "u8_read", {"route": "archives/get", "acc": "801"}, CALLER)
        self.call(app, "u8_read", {"route": "archives/get", "acc": "801"}, OTHER)
        self.assertEqual([c.headers["X-U8co-Caller-Token"] for c in send.calls], [CALLER, OTHER])
        self.assertEqual(app.tokens.secrets(), set())


class DescribeTests(ReadCase):
    def setUp(self):
        super().setUp()
        self.app_, self.send = self.app()
        self.send.add("GET", "/v1/co/meta", body=META)

    def test_fields_via_proxy(self):
        self.send.add("POST", PROXY_PATH, body={"ok": True, "data": FIELDS})
        out = self.call(self.app_, "u8_describe", {"type": "sale_order", "acc": "802"})["structuredContent"]
        self.assertEqual(out["kind"]["name"], "sale_order")
        self.assertEqual(out["fields"]["head"][0]["label"], "客户编码")
        meta, fields = self.send.calls
        self.assertEqual((meta.method, meta.url), ("GET", BASE + "/v1/co/meta"))
        self.assertEqual(meta.headers["Authorization"], "Bearer " + CALLER)
        self.assertEqual(fields.body(), {"acc": "802", "route": "meta/fields", "body": {"type": "sale_order"}})
        self.call(self.app_, "u8_describe", {"gl": True, "acc": "801"})
        self.assertEqual(self.send.calls[-1].body(), {"acc": "801", "route": "meta/fields", "body": {"gl": True}})

    def test_fields_error_kept(self):
        self.send.add("POST", PROXY_PATH, status=403, body={"error": {"code": "read_forbidden"}})
        out = self.call(self.app_, "u8_describe", {"archive": "customer", "acc": "802"})["structuredContent"]
        self.assertEqual(out["archive"]["key"], "cCusCode")
        self.assertEqual(out["fields_error"]["error"]["code"], "read_forbidden")

    def test_meta_cache_keyed_by_token(self):
        self.send.add("POST", PROXY_PATH, body={"ok": True, "data": FIELDS})
        for token in (CALLER, CALLER, OTHER):
            self.call(self.app_, "u8_describe", {"type": "sale_order", "acc": "801"}, token)
        meta = [c for c in self.send.calls if c.path == "/v1/co/meta"]
        self.assertEqual([c.headers["Authorization"] for c in meta], ["Bearer " + CALLER, "Bearer " + OTHER])

    def test_no_acc_with_two_accounts(self):
        # 目录、路由结构不要账套；查字段没给 acc 时不发请求，字段部分为 fields_error，其余照常返回。
        out = self.call(self.app_, "u8_describe", {"type": "sale_order"})
        self.assertFalse(out["isError"], out)
        body = out["structuredContent"]
        self.assertEqual(body["kind"]["name"], "sale_order")
        expected = {"code": "bad_arguments", "message": "查字段需要指定 acc（账套号）", "retryable": False, "field": "acc"}
        self.assertEqual(body["fields_error"], {"status": 0, "error": expected})
        self.assertEqual([c.path for c in self.send.calls], ["/v1/co/meta"])
        self.send.add("GET", "/v1/openapi.json", body={"openapi": "3.1.0", "paths": {}})
        self.assertFalse(self.call(self.app_, "u8_describe", {"route": "archives/get"})["isError"])
        self.assertFalse(self.call(self.app_, "u8_describe", {})["isError"])
        self.assertNotIn(PROXY_PATH, [c.path for c in self.send.calls])

    def test_one_account_fields_default(self):
        app, send = self.app(accounts=("801",))
        send.add("GET", "/v1/co/meta", body=META)
        send.add("POST", PROXY_PATH, body={"ok": True, "data": FIELDS})
        out = self.call(app, "u8_describe", {"archive": "customer"})["structuredContent"]
        self.assertNotIn("fields_error", out)
        self.assertEqual(send.calls[-1].body(), {"acc": "801", "route": "meta/fields", "body": {"archive": "customer"}})

    def test_openapi_cache_keyed_by_token(self):
        # 本服务不验签：另一个令牌（哪怕是伪造的）不能拿到别人取来缓存的 openapi，必须自己再向 API 取一次。
        self.send.add("GET", "/v1/openapi.json", body={"openapi": "3.1.0", "paths": {}})
        for token in (CALLER, CALLER, "forged-opaque-token"):
            self.assertFalse(self.call(self.app_, "u8_describe", {"route": "archives/get"}, token)["isError"])
        calls = [c for c in self.send.calls if c.path == "/v1/openapi.json"]
        self.assertEqual([c.headers["Authorization"] for c in calls], ["Bearer " + CALLER, "Bearer forged-opaque-token"])

    def test_openapi_error_scrubbed(self):
        error = {"code": "unauthorized", "message": f"令牌 {CALLER} 无效"}
        self.send.add("GET", "/v1/openapi.json", status=401, body={"error": error})
        result = self.call(self.app_, "u8_describe", {"route": "archives/get"})
        self.assertTrue(result["isError"])
        self.assertNotIn(CALLER, result["content"][0]["text"])
        self.assertIn("***", result["structuredContent"]["error"]["message"])

    def test_catalog_needs_no_call(self):
        out = self.call(self.app_, "u8_describe", {"acc": "801"})
        self.assertFalse(out["isError"])
        self.assertEqual(self.send.calls, [])


class ErrorTests(ReadCase):
    def failure(self, status: int, body: object = None, raw: bytes | None = None) -> dict:
        app, send = self.app()
        send.add("POST", PROXY_PATH, status=status, body=body, raw=raw)
        result = self.call(app, "u8_read", {"route": "archives/get", "acc": "802"})
        self.assertTrue(result["isError"], result)
        self.assertEqual(result["structuredContent"]["status"], status)
        return result["structuredContent"]["error"]

    def test_known_codes(self):
        cases = [
            (409, "binding_missing", "当前用户在账套 802 未绑定 U8 操作员，无法按 U8 权限查询"),
            (403, "read_forbidden", "当前用户无账套 802 的读取权限"),
            (403, "no_permission", "当前用户绑定的 U8 操作员在账套 802 无此查询的功能权限"),
        ]
        for status, code, message in cases:
            with self.subTest(code=code):
                error = self.failure(status, {"error": {"code": code, "message": "王小明 客户甲 12345.67"}})
                self.assertEqual((error["code"], error["message"], error["retryable"]), (code, message, False))
                self.assertIn("hint", error)
        error = self.failure(403, {"error": {"code": "read_forbidden"}})
        self.assertEqual(error["hint"], "向管理员申请该账套的读取权限")
        error = self.failure(400, {"error": {"code": "forbidden_field"}})
        self.assertEqual(error["code"], "forbidden_field")
        error = self.failure(401, {"error": {"code": "unauthorized", "message": "x"}})
        self.assertEqual((error["code"], error["retryable"]), ("proxy_unauthorized", False))
        self.assertIn("person_proxy.token_file", error["message"])

    def test_api_error_passed_through_sanitised(self):
        api = {
            "code": "not_found",
            "message": "单据 DEMO-001 不存在",
            "field": "id",
            "retryable": False,
            "hint": "别的内容",
            "detail": {"rows": [1]},
        }
        error = self.failure(404, {"error": api})
        self.assertEqual(error, {"code": "not_found", "message": "单据 DEMO-001 不存在", "retryable": False, "field": "id"})

    def test_unknown_codes_pass_through(self):
        # 不是已知拒绝码的 403、409 照 API 的错误转述，不当作无权或没绑定。
        for status, code in ((403, "forbidden"), (409, "conflict_state"), (422, "validation_error")):
            with self.subTest(code=code):
                error = self.failure(status, {"error": {"code": code, "message": "文本A"}})
                self.assertEqual((error["code"], error["message"]), (code, "文本A"))
                self.assertNotIn("hint", error)

    def test_bad_fields_dropped(self):
        long_text = "示" * 501
        cases = [
            ({"code": "Bad Code!", "message": "文本A"}, "bad_response"),
            ({"code": "a" * 65, "message": "文本A"}, "bad_response"),
            ({"code": "NullPointerException"}, "bad_response"),
            ({"code": "HTTP_500"}, "bad_response"),
            ({"code": "500_error"}, "bad_response"),
            ({"code": "_private"}, "bad_response"),
            ({"code": "a" * 64}, "a" * 64),
            ({"code": "e2_timeout"}, "e2_timeout"),
            ({"code": 7}, "bad_response"),
        ]
        for api, code in cases:
            with self.subTest(api=api):
                self.assertEqual(self.failure(422, {"error": api})["code"], code)
        error = self.failure(422, {"error": {"code": "invalid", "message": long_text, "field": 3, "retryable": "yes"}})
        self.assertEqual(error["message"], "身份绑定服务返回 HTTP 422（账套 802）")
        self.assertEqual(set(error), {"code", "message", "retryable"})
        self.assertIs(error["retryable"], False)
        self.assertIs(self.failure(503, raw=b"<html>busy</html>")["retryable"], True)
        self.assertEqual(self.failure(503, raw=b"<html>busy</html>")["code"], "bad_response")

    def test_tokens_scrubbed(self):
        api = {"code": "invalid", "message": f"令牌 {PROXY_TOKEN} 和 {CALLER} 不对"}
        error = self.failure(400, {"error": api})
        self.assertNotIn(PROXY_TOKEN, error["message"])
        self.assertNotIn(CALLER, error["message"])
        self.assertIn("***", error["message"])

    def test_bad_success_and_transport(self):
        self.assertEqual(self.failure(200, {"ok": True})["code"], "bad_response")
        self.assertEqual(self.failure(200, {"ok": True, "data": [1]})["code"], "bad_response")
        app, send = self.app()
        send.fail("POST", PROXY_PATH, TransportError("连接被拒绝 " + CALLER, sent=False))
        error = self.error(self.call(app, "u8_read", {"route": "archives/get", "acc": "801"}))
        self.assertEqual((error["code"], error["retryable"]), ("unavailable", True))
        self.assertNotIn(CALLER, error["message"])


class InstructionTests(ReadCase):
    def instructions(self, app: App) -> str:
        reply = Protocol(app).handle_line(json.dumps({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {}}))
        return json.loads(reply)["result"]["instructions"]

    def test_follow_listed_tools(self):
        app, _ = self.app()
        text = self.instructions(app)
        for name in ("u8_describe", "u8_read", "u8_resolve", report_uap.NAME, "当前用户"):
            self.assertIn(name, text)
        self.assertNotIn("u8_write", text)
        app, _ = self.app(accounts=())
        text = self.instructions(app)
        self.assertIn("u8_mgmt_overview", text)
        self.assertNotIn("u8_read", text)


class PromptTests(ReadCase):
    def prompt(self, app: App, token: str) -> str:
        message = {"jsonrpc": "2.0", "id": 1, "method": "prompts/get"}
        message["params"] = {"name": "financial_analysis", "arguments": {"fiscal_year": "2026", "period_to": "3"}}
        with with_incoming(token):
            reply = json.loads(Protocol(app).handle_line(json.dumps(message)))
        return reply["result"]["messages"][0]["content"]["text"]

    def test_hosted_prompts_name_only_listed_tools(self):
        app, _ = self.app(mgmt={"accounts": [{"acc": "801"}]})
        text = self.prompt(app, MGMT_CALLER)
        self.assertIn("u8_mgmt_bs", text)
        self.assertNotIn("u8_read", text)
        # 没有经营管理声明：退回 u8_read 的报表路由，不提经营管理工具和写入。
        text = self.prompt(app, CALLER)
        self.assertIn("u8_read route=reports/gl_balance", text)
        self.assertIn("u8_describe", text)
        for name in ("u8_mgmt_", "u8_write", "u8_idempotency_get"):
            self.assertNotIn(name, text)


class ConfigTests(ReadCase):
    def test_old_location_rejected(self):
        data = config_dict(token={"type": "incoming"}, read_only=True)
        data["mgmt"] = {"accounts": [{"acc": "801"}], "person_proxy": {"url": PROXY_URL, "token_file": "x"}}
        with self.assertRaises(ConfigError) as ctx:
            parse_config(data)
        self.assertEqual(str(ctx.exception), "mgmt.person_proxy 已移到顶层 person_proxy")

    def test_accounts_only_with_incoming_proxy(self):
        proxy = {"url": PROXY_URL, "token_file": str(self.token_file), "accounts": ["801"]}
        with self.assertRaises(ConfigError):
            parse_config(config_dict(person_proxy=proxy))
        self.assertEqual(parse_config(self.config(("801", "803"))).person_proxy.accounts, ("801", "803"))


if __name__ == "__main__":
    unittest.main()
