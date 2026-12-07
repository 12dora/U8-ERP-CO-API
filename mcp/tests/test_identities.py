"""stdio 方式的多个 U8 身份：配置校验、工具定义、按调用选身份注入登录、只读身份、结果标注、--check。"""

from __future__ import annotations

import contextlib
import copy
import io
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from u8co_mcp import identity, server
from u8co_mcp.app_errors import ToolFailure
from u8co_mcp.config import ConfigError, parse_config, read_password
from u8co_mcp.tools import tool_list

from tests.support import PASSWORD, FakeSend, config_dict, env, make_app
from tests.test_describe_fields import FIELDS, META

CLERK_PW = "clerk-pass-456"
AUDITOR_PW = "audit-pass-789"
DESCRIPTION = (
    "U8 身份，缺省 default。default：主管核对（801 / op001）；clerk：业务员录入（801 / op002）；"
    "audit：审计追溯（802 / op003）"
)
AS_TOOLS = ("u8_describe", "u8_read", "u8_resolve", "u8_idempotency_get", "u8_report_uap")


class Case(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.dict(os.environ, env(), clear=False)
        patcher.start()
        self.addCleanup(patcher.stop)
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        self.clerk_file = self.secret("clerk", CLERK_PW)
        self.audit_file = self.secret("audit", AUDITOR_PW)

    def secret(self, name: str, text: str) -> Path:
        path = self.dir / name
        path.write_text(text + "\n", encoding="utf-8")
        path.chmod(0o600)
        return path

    def clerk(self, **over) -> dict:
        item = {
            "name": "clerk",
            "label": "业务员录入",
            "acc": "801",
            "operator": "op002",
            "password_file": str(self.clerk_file),
        }
        return item | over

    def audit(self, **over) -> dict:
        item = {
            "name": "audit",
            "label": "审计追溯",
            "acc": "802",
            "year": "2025",
            "operator": "op003",
            "password_file": str(self.audit_file),
            "read_only": True,
        }
        return item | over

    def config(self, u8: dict | None = None, items: list | None = None, **over) -> dict:
        base = {"acc": "801", "year": "2026", "operator": "op001", "label": "主管核对"} | (u8 or {})
        extra = [self.clerk(), self.audit()] if items is None else items
        return config_dict(u8=base, identities=extra, **over)

    def app(self, u8: dict | None = None, items: list | None = None, send: FakeSend | None = None, **over):
        return make_app(send, **self.config(u8, items, **over))

    def tools(self, app) -> dict:
        return {tool["name"]: tool for tool in app.list_tools()}


class ConfigTests(Case):
    def assertBad(self, data, fragment: str):
        with self.assertRaises(ConfigError) as ctx:
            parse_config(data)
        self.assertIn(fragment, str(ctx.exception))

    def test_default_identity_without_new_keys(self):
        cfg = parse_config(config_dict())
        self.assertEqual((cfg.u8.name, cfg.u8.label, cfg.u8.read_only), ("default", "", False))
        self.assertEqual(cfg.identities, ())

    def test_parse_identities(self):
        cfg = parse_config(self.config(u8={"name": "boss", "read_only": True}))
        self.assertEqual((cfg.u8.name, cfg.u8.label, cfg.u8.read_only), ("boss", "主管核对", True))
        clerk, audit = cfg.identities
        self.assertEqual((clerk.name, clerk.label, clerk.acc, clerk.operator, clerk.year), ("clerk", "业务员录入", "801", "op002", ""))
        self.assertEqual((clerk.password_file, clerk.read_only), (self.clerk_file, False))
        self.assertEqual((audit.acc, audit.year, audit.read_only), ("802", "2025", True))

    def test_year_may_be_integer_and_label_is_trimmed(self):
        cfg = parse_config(self.config(items=[self.clerk(year=2026, label=" 录入 ")]))
        self.assertEqual((cfg.identities[0].year, cfg.identities[0].label), ("2026", "录入"))

    def test_fifteen_items_allowed_sixteen_refused(self):
        def items(count):
            return [self.clerk(name=f"p{i}", operator=f"op{i:03d}") for i in range(count)]

        self.assertEqual(len(parse_config(self.config(items=items(15))).identities), 15)
        self.assertBad(self.config(items=items(16)), "1 到 15 项")

    def test_identities_must_be_a_non_empty_array(self):
        for value in ([], {}, "clerk", None):
            data = self.config()
            data["identities"] = value
            self.assertBad(data, "identities 必须是 1 到 15 项的数组")

    def test_item_shape(self):
        self.assertBad(self.config(items=["clerk"]), "identities[0] 必须是 JSON 对象")
        self.assertBad(self.config(items=[{}]), "identities[0] 缺少 acc, name, operator, password_file")
        item = self.clerk()
        del item["password_file"]
        self.assertBad(self.config(items=[item]), "identities[0] 缺少 password_file")
        self.assertBad(self.config(items=[self.clerk(password="x")]), "identities[0] 有未知的键：password")

    def test_key_path_in_messages(self):
        self.assertBad(self.config(items=[self.clerk(), self.audit(acc="80")]), "identities[1].acc 必须是三位数字账套号")
        self.assertBad(self.config(items=[self.clerk(year="26")]), "identities[0].year 必须是四位年度")
        self.assertBad(self.config(items=[self.clerk(operator=" ")]), "identities[0].operator 必须是非空字符串")
        self.assertBad(self.config(items=[self.clerk(password_file="")]), "identities[0].password_file 必须是非空字符串")
        self.assertBad(self.config(items=[self.clerk(password_file=None)]), "identities[0].password_file 必须是非空字符串")
        self.assertBad(self.config(u8={"acc": "x"}), "u8.acc 必须是三位数字账套号")

    def test_name_rule(self):
        for bad in ("Clerk", "1a", "a b", "", "a" * 33, 5, "中文"):
            self.assertBad(self.config(items=[self.clerk(name=bad)]), "identities[0].name 必须以小写字母开头")
            self.assertBad(self.config(u8={"name": bad}), "u8.name 必须以小写字母开头")
        parse_config(self.config(items=[self.clerk(name="a" + "b" * 31), self.audit(name="c_d-1")]))

    def test_label_rule(self):
        for bad in ("x" * 33, "a\nb", "a\tb", "a\x7fb", 5):
            self.assertBad(self.config(items=[self.clerk(label=bad)]), "identities[0].label 必须是不超过 32 个字符")
            self.assertBad(self.config(u8={"label": bad}), "u8.label 必须是不超过 32 个字符")
        parse_config(self.config(items=[self.clerk(label="x" * 32), self.audit(label="")]))

    def test_read_only_must_be_boolean(self):
        for bad in ("true", 1, None):
            self.assertBad(self.config(items=[self.clerk(read_only=bad)]), "identities[0].read_only 必须是 true 或 false")
            self.assertBad(self.config(u8={"read_only": bad}), "u8.read_only 必须是 true 或 false")

    def test_names_unique_across_default_and_items(self):
        self.assertBad(self.config(items=[self.clerk(name="default")]), "身份名称重复：default")
        self.assertBad(self.config(items=[self.clerk(), self.audit(name="clerk")]), "身份名称重复：clerk")
        self.assertBad(self.config(u8={"name": "clerk"}), "身份名称重复：clerk")

    def test_same_login_twice_refused(self):
        self.assertBad(self.config(items=[self.clerk(operator="op001", year="2026")]), "重复配置没有意义")
        self.assertBad(self.config(items=[self.clerk(), self.clerk(name="again", label="")]), "重复配置没有意义")
        parse_config(self.config(items=[self.clerk(operator="op001", year="2025")]))

    def test_identities_without_u8_refused(self):
        data = self.config()
        del data["u8"]
        self.assertBad(data, "缺少 u8")

    def test_incoming_refuses_identities(self):
        with mock.patch.dict(os.environ):
            os.environ.pop("U8CO_MCP_PASSWORD", None)
            data = self.config(token={"type": "incoming"}, read_only=True)
            self.assertBad(data, "token.type 为 incoming 时不能配置 identities")
            del data["u8"]
            self.assertBad(data, "token.type 为 incoming 时不能配置 identities")

    def test_incoming_has_no_identities(self):
        # 托管方式即使写了 u8 段（不带口令）也没有任何身份：不加 as、不选身份、结果不标注。
        with mock.patch.dict(os.environ):
            os.environ.pop("U8CO_MCP_PASSWORD", None)
            data = config_dict(token={"type": "incoming"}, read_only=True)
            cfg = parse_config(data)
        self.assertIsNotNone(cfg.u8)
        self.assertEqual(identity.all_identities(cfg), ())
        self.assertEqual(identity.choose(cfg, "u8_read", {"route": "health"}), (None, {"route": "health"}))
        self.assertEqual(identity.tag({"ok": True}, cfg, None), {"ok": True})
        tools = tool_list(True)
        self.assertIs(identity.with_identities(tools, cfg), tools)

    def test_errors_never_carry_secret_values(self):
        with self.assertRaises(ConfigError) as ctx:
            parse_config(self.config(items=[self.clerk(password=CLERK_PW)]))
        self.assertNotIn(CLERK_PW, str(ctx.exception))

    def test_password_env_only_for_default_identity(self):
        cfg = parse_config(self.config())
        self.assertEqual(read_password(cfg.u8), PASSWORD)
        self.assertEqual(read_password(cfg.identities[0], use_env=False), CLERK_PW)
        with mock.patch.dict(os.environ, {"U8CO_MCP_PASSWORD": ""}):
            with self.assertRaises(ConfigError):
                read_password(cfg.u8)
        self.clerk_file.unlink()
        with self.assertRaises(ConfigError):
            read_password(cfg.identities[0], use_env=False)


class SchemaTests(Case):
    def test_schemas_identical_without_identities(self):
        before = json.dumps(tool_list(False), ensure_ascii=False)
        app, _ = make_app()
        self.assertEqual(json.dumps(app.list_tools(), ensure_ascii=False), before)
        # u8 段只加新键（名称、说明）时也不变。
        app, _ = make_app(u8={"acc": "801", "operator": "op001", "name": "boss", "label": "主管核对"})
        self.assertEqual(json.dumps(app.list_tools(), ensure_ascii=False), before)

    def test_as_property_on_login_tools(self):
        tools = self.tools(self.app()[0])
        for name in AS_TOOLS:
            prop = tools[name]["inputSchema"]["properties"]["as"]
            self.assertEqual(prop, {"type": "string", "enum": ["default", "clerk", "audit"], "description": DESCRIPTION}, name)
        self.assertNotIn("as", tools["u8_guide"]["inputSchema"]["properties"])

    def test_write_enum_excludes_read_only_identities(self):
        prop = self.tools(self.app()[0])["u8_write"]["inputSchema"]["properties"]["as"]
        self.assertEqual(prop["enum"], ["default", "clerk"])
        self.assertEqual(prop["description"], DESCRIPTION)
        prop = self.tools(self.app(u8={"read_only": True})[0])["u8_write"]["inputSchema"]["properties"]["as"]
        self.assertEqual(prop["enum"], ["clerk"])

    def test_description_without_label_and_custom_default_name(self):
        app, _ = self.app(u8={"name": "boss", "label": ""}, items=[self.clerk(label="")])
        prop = self.tools(app)["u8_read"]["inputSchema"]["properties"]["as"]
        self.assertEqual(prop["description"], "U8 身份，缺省 boss。boss（801 / op001）；clerk（801 / op002）")
        self.assertEqual(prop["enum"], ["boss", "clerk"])

    def test_shared_tool_definitions_not_mutated(self):
        before = copy.deepcopy(tool_list(False))
        app, _ = self.app()
        app.list_tools()
        self.assertEqual(tool_list(False), before)
        self.assertEqual(json.dumps(app.list_tools()), json.dumps(app.list_tools()))

    def test_all_read_only_hides_write(self):
        app, send = self.app(u8={"read_only": True}, items=[self.audit()])
        tools = self.tools(app)
        self.assertNotIn("u8_write", tools)
        self.assertIn("as", tools["u8_read"]["inputSchema"]["properties"])
        result = app.call("u8_write", {"route": "vouchers/create", "body": {}})
        self.assertTrue(result["isError"])
        self.assertEqual(result["structuredContent"]["error"]["code"], "read_only")
        self.assertEqual(send.calls, [])

    def test_single_read_only_identity_hides_write_without_as(self):
        app, _ = make_app(u8={"acc": "801", "operator": "op001", "read_only": True})
        tools = self.tools(app)
        self.assertNotIn("u8_write", tools)
        self.assertNotIn("as", tools["u8_read"]["inputSchema"]["properties"])

    def test_global_read_only_still_hides_write(self):
        app, _ = self.app(read_only=True)
        tools = self.tools(app)
        self.assertNotIn("u8_write", tools)
        self.assertIn("as", tools["u8_read"]["inputSchema"]["properties"])

    def test_single_identity_has_no_as(self):
        app, send = make_app()
        for name in AS_TOOLS + ("u8_write",):
            self.assertNotIn("as", self.tools(app)[name]["inputSchema"]["properties"])
        result = app.call("u8_read", {"route": "vouchers/load", "as": "default"})
        self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments")
        self.assertEqual(send.calls, [])


class ExecuteTests(Case):
    def read(self, app, args: dict | None = None, **extra) -> dict:
        return app.call("u8_read", {"route": "vouchers/load", "body": {"id": 5}} | (args or {}) | extra)

    def test_default_identity_when_as_absent(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/load", body={"ok": True})
        result = self.read(app)
        self.assertFalse(result["isError"])
        body = send.calls[0].body()
        self.assertEqual((body["acc"], body["operator"], body["password"], body["year"]), ("801", "op001", PASSWORD, "2026"))
        self.assertEqual(result["structuredContent"], {"ok": True, "as": "default"})

    def test_chosen_identity_supplies_login_and_as_is_not_sent(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/load")
        result = self.read(app, {"as": "clerk"})
        body = send.calls[0].body()
        self.assertEqual(body, {"id": 5, "acc": "801", "operator": "op002", "password": CLERK_PW, "date": "2026-06-01"})
        self.assertEqual(result["structuredContent"]["as"], "clerk")
        self.assertNotIn("as", send.calls[0].query)

    def test_identity_year_and_account(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/load")
        self.read(app, {"as": "audit"})
        body = send.calls[0].body()
        self.assertEqual((body["acc"], body["operator"], body["password"], body["year"]), ("802", "op003", AUDITOR_PW, "2025"))

    def test_env_password_is_only_for_default_identity(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/load")
        self.read(app, {"as": "clerk"})
        self.read(app)
        self.assertEqual([c.body()["password"] for c in send.calls], [CLERK_PW, PASSWORD])

    def test_secrets_of_used_identities_are_scrubbed(self):
        app, send = self.app()
        error = {"code": "boom", "message": f"口令 {CLERK_PW} 错误", "retryable": False}
        send.add("POST", "/v1/co/vouchers/load", status=400, body={"error": error})
        result = self.read(app, {"as": "clerk"})
        self.assertNotIn(CLERK_PW, json.dumps(result, ensure_ascii=False))
        self.assertEqual(result["structuredContent"]["error"]["message"], "口令 *** 错误")
        self.assertIn(CLERK_PW, app.secrets)
        self.assertNotIn(AUDITOR_PW, app.secrets)

    def test_error_results_carry_as(self):
        app, send = self.app()
        error = {"code": "state_mismatch", "message": "单据已审核", "retryable": False}
        send.add("POST", "/v1/co/vouchers/load", status=409, body={"error": error})
        result = self.read(app, {"as": "clerk"})
        self.assertTrue(result["isError"])
        self.assertEqual(result["structuredContent"], {"status": 409, "error": error, "as": "clerk"})

    def test_missing_password_file_is_config_error_with_as(self):
        app, send = self.app()
        self.clerk_file.unlink()
        result = self.read(app, {"as": "clerk"})
        self.assertTrue(result["isError"])
        self.assertEqual(result["structuredContent"]["error"]["code"], "config_error")
        self.assertEqual(result["structuredContent"]["as"], "clerk")
        self.assertEqual(send.calls, [])

    def test_no_as_key_without_identities(self):
        app, send = make_app()
        send.add("POST", "/v1/co/vouchers/load", body={"ok": True})
        self.assertEqual(self.read(app)["structuredContent"], {"ok": True})

    def test_unknown_as_is_bad_arguments(self):
        app, send = self.app()
        for tool, args in (("u8_read", {"route": "vouchers/load"}), ("u8_write", {"route": "vouchers/create", "body": {}})):
            result = app.call(tool, args | {"as": "nobody"})
            self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments", tool)
        self.assertEqual(send.calls, [])

    def test_choose_rejects_unknown_name_directly(self):
        config = parse_config(self.config())
        with self.assertRaises(ToolFailure) as ctx:
            identity.choose(config, "u8_read", {"as": "nobody"})
        self.assertEqual(ctx.exception.payload["error"]["code"], "bad_arguments")
        self.assertEqual(identity.choose(config, "u8_guide", {"as": "x"}), (None, {"as": "x"}))

    def test_write_with_chosen_identity(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/create", body={"ok": True})
        result = app.call("u8_write", {"route": "vouchers/create", "body": {"x": 1}, "as": "clerk", "dry_run": True})
        self.assertFalse(result["isError"])
        body = send.calls[0].body()
        self.assertEqual((body["operator"], body["password"], body["dry_run"]), ("op002", CLERK_PW, True))
        self.assertNotIn("as", body)
        self.assertEqual(result["structuredContent"]["as"], "clerk")

    def test_write_with_default_identity(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/create", body={"ok": True})
        result = app.call("u8_write", {"route": "vouchers/create", "body": {}})
        self.assertEqual(send.calls[0].body()["operator"], "op001")
        self.assertEqual(result["structuredContent"]["as"], "default")
        self.assertEqual(result["structuredContent"]["idempotency_key"], "generated-key-1")

    def test_read_only_default_identity_refuses_write_without_as(self):
        app, send = self.app(u8={"read_only": True})
        result = app.call("u8_write", {"route": "vouchers/create", "body": {}})
        self.assertTrue(result["isError"])
        error = result["structuredContent"]["error"]
        self.assertEqual((error["code"], error["message"]), ("read_only", "身份 default 只读，不能调用写路由"))
        self.assertEqual(result["structuredContent"]["as"], "default")
        self.assertEqual(send.calls, [])
        # 其余可写身份照常。
        send.add("POST", "/v1/co/vouchers/create")
        self.assertFalse(app.call("u8_write", {"route": "vouchers/create", "body": {}, "as": "clerk"})["isError"])

    def test_read_only_identity_refused_at_call_time(self):
        config = parse_config(self.config())
        with self.assertRaises(ToolFailure) as ctx:
            identity.choose(config, "u8_write", {"as": "audit"})
        error = ctx.exception.payload["error"]
        self.assertEqual((error["code"], error["message"]), ("read_only", "身份 audit 只读，不能调用写路由"))

    def test_read_only_identity_not_accepted_for_write_by_schema(self):
        app, send = self.app()
        result = app.call("u8_write", {"route": "vouchers/create", "body": {}, "as": "audit"})
        self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments")
        self.assertEqual(send.calls, [])

    def test_resolve_idempotency_and_report_use_chosen_identity(self):
        app, send = self.app()
        for route in ("archives/resolve", "idempotency/get", "reports/uap/catalog"):
            send.add("POST", "/v1/co/" + route, body={"ok": True})
        calls = (
            ("u8_resolve", {"items": [{"archive": "customer", "q": "示例"}], "limit": 3}),
            ("u8_idempotency_get", {"route": "vouchers/create", "key": "k1"}),
            ("u8_report_uap", {"action": "catalog", "year": "2024"}),
        )
        for name, args in calls:
            result = app.call(name, args | {"as": "audit"})
            self.assertFalse(result["isError"], name)
            self.assertEqual(result["structuredContent"]["as"], "audit", name)
        for call in send.calls:
            body = call.body()
            self.assertEqual((body["acc"], body["operator"], body["password"]), ("802", "op003", AUDITOR_PW))
            self.assertNotIn("as", body)
        self.assertEqual(send.calls[0].body()["limit"], 3)
        self.assertEqual(send.calls[2].body()["year"], "2024")

    def test_describe_fields_part_uses_chosen_identity(self):
        app, send = self.app()
        send.add("GET", "/v1/co/meta", body=META)
        send.add("POST", "/v1/co/meta/fields", body=FIELDS)
        result = app.call("u8_describe", {"type": "sale_order", "as": "clerk"})
        self.assertFalse(result["isError"])
        self.assertEqual(result["structuredContent"]["as"], "clerk")
        body = next(c for c in send.calls if c.path == "/v1/co/meta/fields").body()
        self.assertEqual((body["operator"], body["password"], body["type"]), ("op002", CLERK_PW, "sale_order"))
        self.assertNotIn("as", body)

    def test_describe_catalog_carries_as(self):
        app, _ = self.app()
        result = app.call("u8_describe", {"as": "clerk"})
        self.assertFalse(result["isError"])
        self.assertEqual(result["structuredContent"]["as"], "clerk")

    def test_body_login_keys_still_forbidden(self):
        app, send = self.app()
        result = self.read(app, {"body": {"operator": "op009"}, "as": "clerk"})
        self.assertEqual(result["structuredContent"]["error"]["code"], "bad_arguments")
        self.assertEqual(send.calls, [])

    def test_identity_does_not_leak_between_calls(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/load")
        self.read(app, {"as": "clerk"})
        self.read(app)
        self.assertEqual([c.body()["operator"] for c in send.calls], ["op002", "op001"])
        self.assertIsNone(identity.acting_identity())

    def test_identity_is_reset_after_a_failed_call(self):
        app, send = self.app()
        send.add("POST", "/v1/co/vouchers/load", 500, {"error": {"code": "internal", "message": "x"}})
        send.fail("POST", "/v1/co/vouchers/load", RuntimeError("boom"))
        send.add("POST", "/v1/co/vouchers/load")
        self.assertTrue(self.read(app, {"as": "clerk"})["isError"])
        self.assertTrue(self.read(app, {"as": "clerk"})["isError"])
        self.assertIsNone(identity.acting_identity())
        self.read(app)
        self.assertEqual([c.body()["operator"] for c in send.calls], ["op002", "op002", "op001"])


class CheckTests(Case):
    def run_check(self, app) -> tuple[int, str]:
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            code = server.check(app)
        return code, err.getvalue()

    def app_with_health(self, **kwargs):
        send = FakeSend()
        send.add("GET", "/v1/co/health", body={"ok": True})
        return self.app(send=send, **kwargs)[0]

    def test_lists_identities_without_secrets(self):
        code, text = self.run_check(self.app_with_health())
        self.assertEqual(code, 0)
        lines = text.splitlines()
        self.assertIn("default 801/op001", lines)
        self.assertIn("clerk 801/op002", lines)
        self.assertIn("audit 802/op003 只读", lines)
        for secret in (PASSWORD, CLERK_PW, AUDITOR_PW):
            self.assertNotIn(secret, text)

    def test_unreadable_password_file_fails(self):
        self.clerk_file.chmod(0o644)
        code, text = self.run_check(self.app_with_health())
        self.assertEqual(code, 1)
        self.assertIn("clerk 801/op002：口令不可用", text)
        self.assertIn("default 801/op001", text.splitlines())
        self.assertNotIn(CLERK_PW, text)

    def test_single_identity_line(self):
        send = FakeSend()
        send.add("GET", "/v1/co/health", body={"ok": True})
        app, _ = make_app(send)
        code, text = self.run_check(app)
        self.assertEqual(code, 0)
        self.assertIn("default 801/op001", text.splitlines())


if __name__ == "__main__":
    unittest.main()
