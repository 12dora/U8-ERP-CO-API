"""通用报表 report-uap catalog、describe、run：正文、本地校验、读取超时、翻页合并、命令行过滤条件和 CSV 输出。
只监听 127.0.0.1。"""

from __future__ import annotations

import contextlib
import io
import json
import unittest
from typing import Any, Callable
from unittest import mock

from co.client.tests.test_u8co_reports import _call, _offline
from co.client.tests.test_u8co_update_close_gen import (
    _AUTH,
    PASSWORD,
    SECRET,
    _argv,
    _assert_signed,
    _Running,
)
from co.client.u8co_cli import _parser, main
from co.client.u8co_cli_report_uap import parse_filters, to_csv
from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_errors import U8CoError
from co.client.u8co_reports_uap import UAP_RUN_TIMEOUT, UapCatalogQuery, UapRunQuery

_REPORT = "SA[__]示例报表"
_COLUMNS = [{"name": "发货数量", "type": "number"}, {"name": "cDefine1", "type": "string"}]


def _page(rows: list, after: str | None = None, columns: list | None = None) -> dict[str, Any]:
    return {"ok": True, "columns": columns or _COLUMNS, "rows": rows, "total": 3, "next": after}


def _limited(wait: object = None) -> U8CoError:
    error = U8CoError(429, "rate_limited", "请求过于频繁")
    error.detail = None if wait is None else {"retry_after_seconds": wait}
    return error


class _Replies:
    """按顺序给出 report_uap_run 的结果（异常就抛出），记下每次的查询。"""

    def __init__(self, *replies: object) -> None:
        self.replies = list(replies)
        self.queries: list[UapRunQuery] = []

    def __call__(self, *args: Any) -> dict[str, Any]:
        # 打桩在类上的是实例，不会绑定成方法，参数是 (call, query)。
        self.queries.append(args[-1])
        reply = self.replies.pop(0)
        if isinstance(reply, Exception):
            raise reply
        return reply


def _all(replies: _Replies, query: UapRunQuery, waits: list) -> dict[str, Any]:
    with mock.patch.object(U8CoClient, "report_uap_run", replies):
        return _offline().report_uap_run_all(_call(), query, sleep=waits.append)


class WireTests(unittest.TestCase):
    def _send(self, invoke: Callable[[U8CoClient], object]) -> tuple[str, dict[str, Any]]:
        with _Running() as bridge:
            invoke(U8CoClient(bridge.base_url, SECRET, timeout=5))
            captured = bridge.capture
        _assert_signed(self, captured)
        sent = json.loads(captured["body"].decode("utf-8"))
        self.assertEqual(list(sent)[:5], _AUTH)
        return captured["path"], sent

    def test_catalog(self) -> None:
        path, sent = self._send(lambda c: c.report_uap_catalog(_call()))
        self.assertEqual(path, "/u8co/v1/reports/uap/catalog")
        self.assertEqual(list(sent), _AUTH)
        query = UapCatalogQuery("SA", "明细", "c1", 500)
        _path, sent = self._send(lambda c: c.report_uap_catalog(_call(), query))
        self.assertEqual(list(sent), _AUTH + ["sub", "q", "after", "limit"])

    def test_describe(self) -> None:
        path, sent = self._send(lambda c: c.report_uap_describe(_call(), _REPORT))
        self.assertEqual(path, "/u8co/v1/reports/uap/describe")
        self.assertEqual(list(sent), _AUTH + ["report"])
        _path, sent = self._send(lambda c: c.report_uap_describe(_call(), "SA0001", "v1"))
        self.assertEqual((sent["report"], sent["view"]), ("SA0001", "v1"))

    def test_run(self) -> None:
        filters = {"dDate": ("2026-08-01", "2026-08-31"), "state": ["甲", "乙", "丙"], "n": 3, "flag": False}
        query = UapRunQuery(_REPORT, "v1", filters, "x" * 300, 1000)
        path, sent = self._send(lambda c: c.report_uap_run(_call(), query))
        self.assertEqual(path, "/u8co/v1/reports/uap/run")
        self.assertEqual(list(sent), _AUTH + ["report", "view", "filters", "after", "limit"])
        self.assertEqual(sent["filters"]["dDate"], ["2026-08-01", "2026-08-31"])
        self.assertIs(sent["filters"]["flag"], False)
        _path, sent = self._send(lambda c: c.report_uap_run(_call(), UapRunQuery(_REPORT)))
        self.assertEqual(list(sent), _AUTH + ["report"])

    def test_run_waits_longer_than_the_bridge_budget(self) -> None:
        seen: list[float] = []

        def _fake(_self: U8CoClient, *_args: object, **kwargs: Any) -> dict[str, Any]:
            seen.append(kwargs["timeout"])
            return {"ok": True}

        with mock.patch.object(U8CoClient, "_call", _fake):
            client = _offline()
            client.report_uap_run(_call(), UapRunQuery(_REPORT))
            client.report_uap_describe(_call(), _REPORT)
            U8CoClient("http://127.0.0.1:9/u8co", SECRET, timeout=300).report_uap_run(_call(), UapRunQuery(_REPORT))
        self.assertEqual(seen, [UAP_RUN_TIMEOUT, 5, 300])
        self.assertGreater(UAP_RUN_TIMEOUT, 60)


class ValidationTests(unittest.TestCase):
    def _refused(self, invoke: Callable[[U8CoClient], object], text: str) -> None:
        with self.assertRaises(ValueError) as caught:
            invoke(_offline())
        self.assertIn(text, str(caught.exception))

    def test_run_rules(self) -> None:
        self._refused(lambda c: c.report_uap_run(_call(), UapRunQuery("")), "report")
        self._refused(lambda c: c.report_uap_run(_call(), UapRunQuery(_REPORT, limit=1001)), "limit")
        for value in (None, {}, [], [True, False], [1, 2, 3], float("nan"), "x" * 1001, ["x"] * 201):
            with self.subTest(value=value):
                query = UapRunQuery(_REPORT, filters={"dDate": value})
                self._refused(lambda c, q=query: c.report_uap_run(_call(), q), "dDate")
        many = UapRunQuery(_REPORT, filters={f"k{index}": 1 for index in range(101)})
        self._refused(lambda c: c.report_uap_run(_call(), many), "100")

    def test_catalog_rules(self) -> None:
        self._refused(lambda c: c.report_uap_catalog(_call(), UapCatalogQuery(sub="S A")), "sub")
        self._refused(lambda c: c.report_uap_catalog(_call(), UapCatalogQuery(limit=501)), "limit")


class AllPagesTests(unittest.TestCase):
    def test_pages_are_merged_and_default_limit_is_the_maximum(self) -> None:
        replies = _Replies(_page([[1, "a"]], "p2"), _page([[2, "b"]], "p3"), _page([[3, None]]))
        waits: list[float] = []
        query = UapRunQuery(_REPORT, filters={"d": "x"})
        result = _all(replies, query, waits)
        self.assertEqual(result["rows"], [[1, "a"], [2, "b"], [3, None]])
        self.assertIsNone(result["next"])
        self.assertEqual(result["total"], 3)
        self.assertEqual([q.after for q in replies.queries], ["", "p2", "p3"])
        self.assertEqual({(q.limit, q.filters["d"]) for q in replies.queries}, {(1000, "x")})
        self.assertEqual(waits, [])

    def test_rate_limit_waits_then_continues(self) -> None:
        replies = _Replies(_page([[1, "a"]], "p2"), _limited(7), _limited(), _limited(9999), _page([[2, "b"]]))
        waits: list[float] = []
        result = _all(replies, UapRunQuery(_REPORT, limit=1), waits)
        self.assertEqual(len(result["rows"]), 2)
        self.assertEqual(waits, [7, 10, 10])

    def test_persistent_rate_limit_and_other_errors_raise(self) -> None:
        waits: list[float] = []
        with self.assertRaises(U8CoError):
            _all(_Replies(*[_limited(1) for _ in range(13)]), UapRunQuery(_REPORT), waits)
        self.assertEqual(len(waits), 12)
        full = U8CoError(503, "u8_license_full", "点数已满")
        with self.assertRaises(U8CoError) as caught:
            _all(_Replies(_page([], "p2"), full), UapRunQuery(_REPORT), [])
        self.assertIs(caught.exception, full)

    def test_inconsistent_pages_raise(self) -> None:
        changed = _page([[1]], None, [{"name": "other"}])
        stuck = _page([[2, "b"]], "p2")
        for second in (changed, stuck):
            with self.subTest(second=second), self.assertRaises(U8CoError):
                _all(_Replies(_page([[1, "a"]], "p2"), second), UapRunQuery(_REPORT), [])


class CliTests(unittest.TestCase):
    def test_filter_syntax(self) -> None:
        parsed = parse_filters(
            ["dDate=2026-08-01..2026-08-31", "from=2026-08-01..", "to=..9", "state=甲,乙", "q=a=b", "empty="]
        )
        self.assertEqual(
            parsed,
            {
                "dDate": ["2026-08-01", "2026-08-31"],
                "from": ["2026-08-01", ""],
                "to": ["", "9"],
                "state": ["甲", "乙"],
                "q": "a=b",
                "empty": "",
            },
        )
        self.assertIsNone(parse_filters(None))
        for bad in (["noequals"], ["=1"], ["a=1", "a=2"]):
            with self.subTest(bad=bad), self.assertRaises(SystemExit):
                parse_filters(bad)

    def test_parse_subcommands(self) -> None:
        parsed = _parser().parse_args(
            ["report-uap", *_argv("run", "--report", _REPORT, "--filter", "a=1", "--filter", "b=2", "--all-pages")]
        )
        self.assertEqual((parsed.command, parsed.uap_command), ("report-uap", "run"))
        self.assertEqual((parsed.filter, parsed.all_pages, parsed.format), (["a=1", "b=2"], True, "json"))
        catalog = _parser().parse_args(["report-uap", *_argv("catalog", "--sub", "SA")])
        self.assertEqual((catalog.uap_command, catalog.sub), ("catalog", "SA"))
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            _parser().parse_args(["report-uap", *_argv("describe")])

    def test_csv_uses_u8_column_names(self) -> None:
        text = to_csv(_page([[1.5, None], [True, "甲,乙"]]))
        self.assertEqual(text, '发货数量,cDefine1\n1.5,\ntrue,"甲,乙"\n')

    def _main(self, argv: list[str], method: str, fake: Callable[..., Any]) -> tuple[int, str, str]:
        out, err = io.StringIO(), io.StringIO()
        with (
            mock.patch("co.client.u8co_cli._secret", return_value=SECRET),
            mock.patch("co.client.u8co_cli._password", return_value=PASSWORD),
            mock.patch.object(U8CoClient, method, fake),
            contextlib.redirect_stdout(out),
            contextlib.redirect_stderr(err),
        ):
            code = main(argv)
        return code, out.getvalue(), err.getvalue()

    def test_main_prints_csv_and_points_at_the_next_page(self) -> None:
        argv = ["report-uap", *_argv("run", "--report", _REPORT, "--format", "csv")]
        code, out, err = self._main(argv, "report_uap_run", _Replies(_page([[1, "a"]], "p2")))
        self.assertEqual((code, out), (0, "发货数量,cDefine1\n1,a\n"))
        self.assertIn("--after p2", err)

    def test_main_all_pages_prints_json(self) -> None:
        argv = ["report-uap", *_argv("run", "--report", _REPORT, "--all-pages")]
        code, out, _err = self._main(argv, "report_uap_run_all", lambda *_args: _page([[1, "a"]]))
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["rows"], [[1, "a"]])
        self.assertTrue(out.endswith("\n"))

    def test_main_describe(self) -> None:
        seen: list = []

        def _fake(_self: U8CoClient, _call_: U8Call, report: str, view: str) -> dict[str, Any]:
            seen.append((report, view))
            return {"ok": True}

        argv = ["report-uap", *_argv("describe", "--report", "SA0001")]
        code, _out, _err = self._main(argv, "report_uap_describe", _fake)
        self.assertEqual((code, seen), (0, [("SA0001", "")]))


if __name__ == "__main__":
    unittest.main()
