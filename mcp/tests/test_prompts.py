"""提示模板：prompts/list、prompts/get、按会话工具取材、参数校验。"""

from __future__ import annotations

import json
import re
import unittest

from u8co_mcp import mgmt, prompts
from u8co_mcp.config import MAX_ACCOUNTS
from u8co_mcp.protocol import Protocol
from u8co_mcp.tools import route_names

from tests.support import make_app
from tests.test_mgmt import MgmtCase
from tests.test_protocol import rpc

NAMES = ["business_analysis", "financial_analysis", "operations_analysis"]
ARGS = {"fiscal_year": "2026", "period_to": "6"}
ALL_MGMT = set(mgmt.ROUTES)
ALL_ROUTES = set(route_names("read")) | {"reports/sales_otif"}
_TOOL_WORD = re.compile(r"\bu8_[a-z_]+")


def text_of(reply: dict) -> str:
    return reply["messages"][0]["content"]["text"]


class ListTests(unittest.TestCase):
    def test_three_prompts_with_arguments(self):
        items = prompts.list_prompts()
        self.assertEqual([p["name"] for p in items], NAMES)
        for item in items:
            self.assertTrue(item["title"] and item["description"])
            required = {a["name"] for a in item["arguments"] if a["required"]}
            self.assertEqual(required, {"fiscal_year", "period_to"})
            self.assertEqual(
                [a["name"] for a in item["arguments"]], ["fiscal_year", "period_to", "period_from", "accounts"]
            )

    def test_steps_use_existing_tools(self):
        for steps in prompts._STEPS.values():
            for tool, _text in steps:
                self.assertIn(tool, ALL_MGMT)


class ContentTests(unittest.TestCase):
    def get(self, name, args, tools, routes=ALL_ROUTES) -> str:
        return text_of(prompts.get_prompt(name, args, tools, routes))

    def test_mgmt_tools_used_in_order(self):
        tools = ALL_MGMT | {"u8_guide", "u8_read", "u8_describe"}
        text = self.get("business_analysis", dict(ARGS, accounts="801, 802"), tools)
        self.assertIn('fiscal_year=2026, period_from=1, period_to=6, accounts=["801", "802"]', text)
        order = [text.index(n) for n in ("u8_mgmt_overview", "u8_mgmt_pnl", "u8_mgmt_sales", "u8_mgmt_arap")]
        self.assertEqual(order, sorted(order))
        self.assertNotIn("u8_read", text)
        self.assertIn("compare=prior_year", text)
        text = self.get("financial_analysis", ARGS, tools)
        for name in ("u8_mgmt_bs", "u8_mgmt_ratios", "u8_mgmt_pnl"):
            self.assertIn(name, text)
        self.assertNotIn("accounts=", text)
        text = self.get("operations_analysis", ARGS, tools)
        self.assertIn("u8_mgmt_ops", text)

    def test_only_listed_tools_are_named(self):
        scenarios = [ALL_MGMT | {"u8_read", "u8_describe"}, {"u8_mgmt_pnl", "u8_mgmt_ops"}, {"u8_read"}, {"u8_guide"}]
        for tools in scenarios:
            for name in NAMES:
                with self.subTest(name=name, tools=sorted(tools)):
                    text = self.get(name, ARGS, tools)
                    self.assertLessEqual(set(_TOOL_WORD.findall(text)), tools)

    def test_partial_mgmt_tools_skip_missing_steps(self):
        text = self.get("business_analysis", ARGS, {"u8_mgmt_pnl", "u8_read"})
        self.assertIn("u8_mgmt_pnl", text)
        self.assertNotIn("u8_mgmt_sales", text)
        self.assertNotIn("u8_read", text)

    def test_fallback_to_read_reports(self):
        expected = {
            "business_analysis": ["customer_churn", "sales_price_history", "open_orders"],
            "financial_analysis": ["gl_balance", "arap_aging", "cash_flow"],
            "operations_analysis": [
                "stock_age",
                "production_daily",
                "mo_progress",
                "qm_pass_rate",
                "arrival_otif",
                "sales_otif",
            ],
        }
        for name, reports in expected.items():
            text = self.get(name, ARGS, {"u8_read", "u8_describe"})
            self.assertNotIn("u8_mgmt_", text)
            self.assertIn("u8_describe", text)
            positions = [text.index(f"route=reports/{report}") for report in reports]
            self.assertEqual(positions, sorted(positions), name)
        # 路由不在目录里（旧版目录没有 sales_otif）就不列。
        text = self.get("operations_analysis", ARGS, {"u8_read"}, ALL_ROUTES - {"reports/sales_otif"})
        self.assertNotIn("sales_otif", text)
        self.assertNotIn("u8_describe", text)

    def test_no_tools(self):
        for name in NAMES:
            text = self.get(name, ARGS, {"u8_guide"})
            self.assertIn("没有可用的分析工具", text)
            self.assertNotIn("route=", text)
        self.assertIn("没有可用的分析工具", self.get("business_analysis", ARGS, {"u8_read"}, set()))

    def test_concise(self):
        for tools in (ALL_MGMT | {"u8_read", "u8_describe"}, {"u8_read", "u8_describe"}):
            for name in NAMES:
                text = self.get(name, dict(ARGS, period_from="1", accounts="801,802,803"), tools)
                self.assertLessEqual(len(text), 1200, (name, len(text)))

    def test_prior_period_only_when_window_fits(self):
        tools = ALL_MGMT
        for start, end, ok in ((1, 3, True), (4, 6, True), (7, 12, True), (3, 8, False), (2, 3, False), (1, 12, True)):
            text = self.get("business_analysis", dict(ARGS, period_from=str(start), period_to=str(end)), tools)
            self.assertEqual("compare=prior_period" in text, ok, (start, end))
            self.assertIn("compare=prior_year", text)

    def test_integer_arguments_and_defaults(self):
        reply = prompts.get_prompt("business_analysis", {"fiscal_year": 2026, "period_to": 3}, ALL_MGMT, ALL_ROUTES)
        self.assertIn("period_from=1, period_to=3", text_of(reply))
        self.assertEqual(reply["messages"][0]["role"], "user")
        self.assertEqual(reply["messages"][0]["content"]["type"], "text")
        self.assertIn("2026", reply["description"])

    def test_bad_arguments(self):
        bad = [
            ("nope", ARGS),
            ("business_analysis", {}),
            ("business_analysis", {"fiscal_year": "2026"}),
            ("business_analysis", {"period_to": "6"}),
            ("business_analysis", {"fiscal_year": "1999", "period_to": "6"}),
            ("business_analysis", {"fiscal_year": "abc", "period_to": "6"}),
            ("business_analysis", {"fiscal_year": "2026", "period_to": "13"}),
            ("business_analysis", {"fiscal_year": True, "period_to": "6"}),
            ("business_analysis", dict(ARGS, period_from="7")),
            ("business_analysis", dict(ARGS, period_from="0")),
            ("business_analysis", dict(ARGS, accounts="80a")),
            ("business_analysis", dict(ARGS, accounts=801)),
            ("business_analysis", dict(ARGS, accounts=",".join(str(800 + i) for i in range(1, MAX_ACCOUNTS + 2)))),
        ]
        for name, args in bad:
            with self.subTest(name=name, args=args), self.assertRaises(prompts.PromptError):
                prompts.get_prompt(name, args, ALL_MGMT, ALL_ROUTES)


class ProtocolPromptTests(MgmtCase):
    def ask(self, proto: Protocol, method: str, params=None) -> dict:
        return json.loads(proto.handle_line(rpc(method, params)))

    def test_list_and_get_with_mgmt_tools(self):
        app, _send = self.app()
        proto = Protocol(app)
        listed = self.ask(proto, "prompts/list")["result"]["prompts"]
        self.assertEqual([p["name"] for p in listed], NAMES)
        result = self.ask(proto, "prompts/get", {"name": "financial_analysis", "arguments": ARGS})["result"]
        text = text_of(result)
        self.assertIn("u8_mgmt_bs", text)
        self.assertNotIn("u8_read", text)

    def test_get_without_mgmt_uses_read_reports(self):
        # 令牌没有经营管理声明时只有通用工具，提示退回报表路由。
        self.token("opaque-token-value")
        app, _send = self.app()
        reply = self.ask(Protocol(app), "prompts/get", {"name": "business_analysis", "arguments": ARGS})
        text = text_of(reply["result"])
        self.assertNotIn("u8_mgmt_", text)
        self.assertIn("route=reports/customer_churn", text)

    def test_invalid_params_are_32602(self):
        app, _send = self.app()
        proto = Protocol(app)
        cases = [
            {"name": "unknown_prompt", "arguments": ARGS},
            {"name": "business_analysis"},
            {"name": "business_analysis", "arguments": {"fiscal_year": "2026"}},
            {"name": "business_analysis", "arguments": ["x"]},
            {"arguments": ARGS},
            {"name": 5, "arguments": ARGS},
        ]
        for params in cases:
            with self.subTest(params=params):
                self.assertEqual(self.ask(proto, "prompts/get", params)["error"]["code"], -32602)
        self.assertEqual(self.ask(proto, "prompts/get")["error"]["code"], -32602)

    def test_plain_app_without_mgmt(self):
        app, _send = make_app()
        reply = self.ask(Protocol(app), "prompts/get", {"name": "operations_analysis", "arguments": ARGS})
        text = text_of(reply["result"])
        self.assertIn("route=reports/stock_age", text)


if __name__ == "__main__":
    unittest.main()
