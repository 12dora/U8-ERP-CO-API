"""库存展望（stock_forecast）、销售毛利分析（sales_margin）：正文、本地校验和命令行解析。只监听 127.0.0.1。"""

from __future__ import annotations

import contextlib
import io
import json
import unittest
from typing import Any, Callable

from co.client.tests.test_u8co_update_close_gen import SECRET, _AUTH, _argv, _assert_signed, _run_main, _Running
from co.client.tests.test_u8co_reports import _call, _offline
from co.client.u8co_cli import _parser
from co.client.u8co_cli_reports_stock import sales_margin_query, stock_forecast_query
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_reports_forecast import SalesMarginQuery, StockForecastQuery


class WireTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertNotIn("password", sent)
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_stock_forecast(self) -> None:
        path, sent = self._send(lambda c: c.report_stock_forecast(_call(), StockForecastQuery()))
        self.assertEqual(path, "/u8co/v1/reports/stock_forecast")
        self.assertEqual(list(sent), _AUTH)
        full = StockForecastQuery(
            ("I1", "I2"), ("W1",), "01", "2026-12-31", False, False, True, True, "opaque", 100,
        )
        _path, sent = self._send(lambda c: c.report_stock_forecast(_call(), full))
        self.assertEqual(
            list(sent),
            _AUTH + ["inv", "wh", "inv_class", "date_to", "by_wh", "nonzero", "include_frozen", "timeline", "after", "limit"],
        )
        self.assertEqual((sent["inv"], sent["by_wh"], sent["nonzero"], sent["timeline"]), (["I1", "I2"], False, False, True))

    def test_sales_margin(self) -> None:
        path, sent = self._send(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-01-01")))
        self.assertEqual(path, "/u8co/v1/reports/sales_margin")
        self.assertEqual(list(sent), _AUTH + ["date_from"])
        full = SalesMarginQuery(
            "2026-01-01", "2026-03-31", ("inventory", "person"), ("C1",), ("I1",), "01", ("D1",), ("P1",), True, 50,
        )
        _path, sent = self._send(lambda c: c.report_sales_margin(_call(), full))
        self.assertEqual(
            list(sent),
            _AUTH + ["date_from", "date_to", "group_by", "customer", "inv", "inv_class", "department", "person",
                     "include_unverified", "limit"],
        )
        self.assertEqual(sent["group_by"], ["inventory", "person"])
        _path, sent = self._send(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-01-01", group_by=())))
        self.assertEqual(sent["group_by"], [])


class ValidationTests(unittest.TestCase):
    def _refused(self, invoke: Callable[[U8CoClient], object], text: str) -> None:
        with self.assertRaises(ValueError) as caught:
            invoke(_offline())
        self.assertIn(text, str(caught.exception))

    def test_forecast_rules(self) -> None:
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(inv=())), "inv")
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(wh=("W",) * 21)), "wh")
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(inv_class="01%")), "inv_class")
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(date_to="2026-13-01")), "date_to")
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(by_wh=1)), "布尔")
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(limit=1001)), "limit")
        self._refused(lambda c: c.report_stock_forecast(_call(), StockForecastQuery(timeline=True, limit=101)), "timeline")

    def test_margin_rules(self) -> None:
        self._refused(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-1-1")), "date_from")
        self._refused(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-02-01", "2026-01-01")), "date_from")
        self._refused(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-01-01", group_by=("x",))), "group_by")
        dup = SalesMarginQuery("2026-01-01", group_by=("customer", "customer"))
        self._refused(lambda c: c.report_sales_margin(_call(), dup), "group_by")
        self._refused(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-01-01", customer=())), "customer")
        self._refused(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-01-01", include_unverified=1)), "布尔")
        self._refused(lambda c: c.report_sales_margin(_call(), SalesMarginQuery("2026-01-01", limit=0)), "limit")


class CliTests(unittest.TestCase):
    def test_parse(self) -> None:
        argv = _argv("report-stock-forecast", "--inv", "I1", "--inv", "I2", "--no-wh", "--include-zero", "--timeline", "--limit", "20")
        query = stock_forecast_query(_parser().parse_args(argv))
        self.assertEqual(query, StockForecastQuery(inv=("I1", "I2"), by_wh=False, nonzero=False, timeline=True, limit=20))
        argv = _argv("report-sales-margin", "--date-from", "2026-01-01", "--group-by", "inventory", "--group-by", "person", "--include-unverified")
        query = sales_margin_query(_parser().parse_args(argv))
        self.assertEqual(query, SalesMarginQuery("2026-01-01", group_by=("inventory", "person"), include_unverified=True))
        with contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit):
                _parser().parse_args(_argv("report-sales-margin"))
            with self.assertRaises(SystemExit):
                _parser().parse_args(_argv("report-sales-margin", "--date-from", "2026-01-01", "--group-by", "warehouse"))

    def test_main_wires_reports(self) -> None:
        seen: dict[str, Any] = {}

        def _fake(name: str) -> Callable[..., dict[str, Any]]:
            def invoke(self: U8CoClient, call: U8Call, query: object = None) -> dict[str, Any]:
                seen[name] = query
                return {"ok": True}

            return invoke

        cases = (
            (_argv("report-stock-forecast", "--date-to", "2026-12-31"), "report_stock_forecast",
             StockForecastQuery(date_to="2026-12-31")),
            (_argv("report-sales-margin", "--date-from", "2026-01-01"), "report_sales_margin", SalesMarginQuery("2026-01-01")),
        )
        for argv, method, want in cases:
            self.assertEqual(_run_main(argv, method, _fake(method)), 0)
            self.assertEqual(seen[method], want)


if __name__ == "__main__":
    unittest.main()
