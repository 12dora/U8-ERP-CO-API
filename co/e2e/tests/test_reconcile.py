"""对账命令（co/e2e/reconcile*）：比较的计算、容差、未映射、行键差异、翻页取数和单个配对。全部离线，用假的桥响应。"""

from __future__ import annotations

import unittest

from co.client.u8co_client import U8Call
from co.client.u8co_errors import U8CoError
from co.e2e.reconcile_compare import (
    DIFF_LIMIT,
    FAIL,
    PASS,
    UNMAPPED,
    column_index,
    compare_total,
    evaluate,
    key_diff,
    our_value,
    skip_rows,
    u8_value,
    window_rows,
)
from co.e2e.reconcile_fetch import Link, TooBig, walk_route, walk_uap
from co.e2e.reconcile_model import COUNT_INFO, MONEY, QTY, Ctx, Pair, Period, Total
from co.e2e.reconcile_run import run_pair

_CALL = U8Call("801", "2026", "op001", "pw-placeholder-123", "2026-08-31")
_OK_CHECK = {"dbts_before": 10, "dbts_after": 10, "updates_before": 5, "updates_after": 5,
             "new_tables_before": 0, "new_tables_after": 0, "ok": True}
_COLUMNS = [{"name": "dlid", "type": "number"}, {"name": "idlsid", "type": "number"},
            {"name": "发货数量", "type": "number"}, {"name": "开票金额本币", "type": "number"}]


def _pair(**changes: object) -> Pair:
    base = dict(
        id="sample", title="示例", route="reports/dispatch_match",
        params=lambda c: {"date_from": c.period.first, "date_to": c.period.last, "limit": 2},
        report="SA[__]示例报表", view="", filters=lambda c: {"dDate": [c.period.first, c.period.last]},
        family="Sample.Family",
        totals=(Total("shipped_qty", "sum:shipped_qty", ("发货数量",), QTY),
                Total("invoiced", "totals.invoiced", ("开票金额本币",), MONEY)),
        keys=("id", "line_id"), u8_keys=(("dlid",), ("idlsid",)),
    )
    base.update(changes)
    return Pair(**base)


class _Bridge:
    """假桥：路由按 after 给两页；UAP 按 after 给两页，第一页带 readonly_check。可配置先回一次 429。"""

    def __init__(self, rows: list[list] | None = None, check: dict | None = None, busy: int = 0) -> None:
        self.calls: list[tuple[str, dict]] = []
        self.rows = rows if rows is not None else [[1, 1, 2.0, 10.0], [1, 2, 3.0, 5.01]]
        self.check = _OK_CHECK if check is None else check
        self.busy = busy

    def call(self, path: str, fields: dict) -> dict:
        self.calls.append((path, dict(fields)))
        if path == "/v1/reports/uap/run":
            return self._uap(fields)
        if fields.get("after") is None:
            return {"ok": True, "items": [{"id": 1, "line_id": 1, "shipped_qty": 2}], "next": "c1",
                    "totals": {"invoiced": 15.01}}
        return {"ok": True, "items": [{"id": 1, "line_id": 2, "shipped_qty": 3}], "next": None}

    def _uap(self, fields: dict) -> dict:
        if self.busy:
            self.busy -= 1
            error = U8CoError(429, "rate_limited", "稍后再试")
            error.detail = {"retry_after_seconds": 7}
            raise error
        if fields.get("after") is None:
            return {"ok": True, "columns": _COLUMNS, "rows": self.rows[:1], "next": "u1", "readonly_check": self.check,
                    "timing": {"login_wait_ms": 1, "getsql_ms": 300, "read_ms": 4}, "cache_hit": False}
        return {"ok": True, "columns": _COLUMNS, "rows": self.rows[1:], "next": None,
                "timing": {"login_wait_ms": 0, "getsql_ms": 0, "read_ms": 3}}


def _link(bridge: _Bridge, cap: int = 50000, slept: list | None = None) -> Link:
    waits = slept if slept is not None else []
    return Link(bridge, _CALL, cap=cap, sleep=waits.append, clock=lambda: 0.0)


class CompareTest(unittest.TestCase):
    def test_our_value_specs(self) -> None:
        items = [{"qty": 1.5}, {"qty": "2"}, {"qty": None}]
        first = {"totals": {"amt": 3.25}, "total_debit": 7}
        self.assertEqual(our_value(first, items, "sum:qty"), 3.5)
        self.assertEqual(our_value(first, items, "count"), 3.0)
        self.assertEqual(our_value(first, items, "totals.amt"), 3.25)
        self.assertEqual(our_value(first, items, "total_debit"), 7.0)
        self.assertIsNone(our_value(first, items, "totals.missing"))
        self.assertIsNone(our_value(first, items, "last:qty"))

    def test_column_lookup_by_name_then_caption(self) -> None:
        columns = [{"name": "Cell27", "caption": "完工数量"}, {"name": "iAmo"}]
        self.assertEqual(column_index(columns, ("iamo",)), 1)
        self.assertEqual(column_index(columns, ("不存在", "完工数量")), 0)
        self.assertIsNone(column_index(columns, ("不存在",)))

    def test_u8_sum_rounds_each_value_first(self) -> None:
        total = Total("amt", "totals.amt", ("金额",), MONEY)
        value, column = u8_value([{"name": "金额"}], [[1.004], [1.004], ["2,000.10"], [None]], total)
        self.assertEqual(column, "金额")
        self.assertAlmostEqual(value, 2002.10, places=6)

    def test_money_tolerance(self) -> None:
        total = Total("amt", "totals.amt", ("金额",), MONEY)
        self.assertEqual(compare_total(total, 100.00, 100.01, "金额")["status"], PASS)
        self.assertEqual(compare_total(total, 100.00, 100.02, "金额")["status"], FAIL)
        self.assertEqual(compare_total(total, 100.0, 100.014, "金额")["status"], FAIL)

    def test_qty_tolerance(self) -> None:
        total = Total("qty", "sum:qty", ("数量",), QTY)
        self.assertEqual(compare_total(total, 1.0, 1.0000004, "数量")["status"], PASS)
        self.assertEqual(compare_total(total, 1.0, 1.00001, "数量")["status"], FAIL)

    def test_unmapped_column_is_not_a_failure(self) -> None:
        total = Total("amt", "totals.amt", ("没有这一列",), MONEY)
        self.assertEqual(compare_total(total, 1.0, None, None)["status"], UNMAPPED)

    def test_key_diff_normalises_numbers_and_caps_list(self) -> None:
        pair = _pair()
        items = [{"id": i, "line_id": 1} for i in range(30)]
        rows = [[float(i), "1", 0, 0] for i in range(5)]
        diff = key_diff(pair, items, _COLUMNS, rows)
        self.assertEqual(diff["status"], FAIL)
        self.assertEqual(diff["only_ours_count"], 25)
        self.assertEqual(diff["only_u8_count"], 0)
        self.assertEqual(len(diff["only_ours"]), DIFF_LIMIT)

    def test_key_diff_unmapped_when_column_missing(self) -> None:
        pair = _pair(u8_keys=(("dlid",), ("没有",)))
        self.assertEqual(key_diff(pair, [], _COLUMNS, [])["status"], UNMAPPED)

    def test_skip_and_window_rows(self) -> None:
        columns = [{"name": "cdigest"}, {"name": "CreateDate"}]
        rows = [["收款", "2026-08-03"], ["本月合计", "2026-08-31"], ["付款", "2026-07-30T10:00:00"]]
        pair = _pair(u8_skip=((("cdigest",), ("本月合计",)),), u8_window=("CreateDate",))
        kept = skip_rows(pair, columns, rows)
        self.assertEqual(len(kept), 2)
        window, found = window_rows(pair, columns, kept, "2026-08-01", "2026-08-31")
        self.assertTrue(found)
        self.assertEqual(window, [["收款", "2026-08-03"]])
        _rows, found = window_rows(_pair(u8_window=("没有",)), columns, rows, "2026-08-01", "2026-08-31")
        self.assertFalse(found)

    def _u8(self, rows: list[list], check: object = _OK_CHECK) -> dict:
        return {"columns": _COLUMNS, "rows": rows, "readonly_check": check, "first": "2026-08-01", "last": "2026-08-31"}

    def test_evaluate_pass_fail_unmapped(self) -> None:
        ours = {"first": {"totals": {"invoiced": 15.0}}, "items": [{"id": 1, "line_id": 1, "shipped_qty": 2}]}
        self.assertEqual(evaluate(_pair(), ours, self._u8([[1, 1, 2, 15.0]]))["status"], PASS)
        self.assertEqual(evaluate(_pair(), ours, self._u8([[1, 1, 2, 16.0]]))["status"], FAIL)
        unmapped = _pair(totals=(Total("shipped_qty", "sum:shipped_qty", ("发货数量",), QTY),
                                 Total("x", "totals.x", ("没有",))), keys=())
        ours_x = dict(ours, first={"totals": {"x": 1}})
        self.assertEqual(evaluate(unmapped, ours_x, self._u8([[1, 1, 2, 15.0]]))["status"], UNMAPPED)

    def test_count_info_mode_does_not_fail(self) -> None:
        ours = {"first": {"totals": {"invoiced": 15.0}}, "items": [{"id": 1, "line_id": 1, "shipped_qty": 2}]}
        pair = _pair(count=COUNT_INFO, keys=())
        result = evaluate(pair, ours, self._u8([[1, 1, 2, 15.0], [9, 9, 0, 0]]))
        self.assertEqual(result["count"]["status"], "info")
        self.assertEqual(result["status"], PASS)
        keyed = evaluate(_pair(count=COUNT_INFO), ours, self._u8([[1, 1, 2, 15.0], [9, 9, 0, 0]]))
        self.assertEqual(keyed["keys"]["status"], "info")
        self.assertEqual(keyed["keys"]["only_u8_count"], 1)
        self.assertEqual(keyed["status"], PASS)

    def test_readonly_proof_required(self) -> None:
        ours = {"first": {"totals": {"invoiced": 15.0}}, "items": [{"id": 1, "line_id": 1, "shipped_qty": 2}]}
        bad = dict(_OK_CHECK, dbts_after=11, ok=False)
        self.assertEqual(evaluate(_pair(), ours, self._u8([[1, 1, 2, 15.0]], bad))["status"], FAIL)
        missing = evaluate(_pair(), ours, self._u8([[1, 1, 2, 15.0]], None))
        self.assertEqual(missing["status"], FAIL)
        self.assertEqual(missing["readonly"]["status"], FAIL)


class FetchTest(unittest.TestCase):
    def test_walk_route_pages_and_cap(self) -> None:
        bridge = _Bridge()
        got = walk_route(_link(bridge), "reports/dispatch_match", {"limit": 2})
        self.assertEqual(len(got.items), 2)
        self.assertEqual(got.pages, 2)
        self.assertEqual(bridge.calls[1][1]["after"], "c1")
        self.assertEqual(bridge.calls[0][0], "/v1/reports/dispatch_match")
        with self.assertRaises(TooBig):
            walk_route(_link(_Bridge(), cap=1), "reports/dispatch_match", {})

    def test_walk_uap_verify_readonly_first_page_only_and_retry(self) -> None:
        slept: list = []
        bridge = _Bridge(busy=1)
        got = walk_uap(_link(bridge, slept=slept), "SA[__]示例报表", "v1", {"dDate": ["2026-08-01", "2026-08-31"]})
        self.assertEqual(slept, [7])
        uap = [fields for path, fields in bridge.calls if path == "/v1/reports/uap/run"]
        self.assertTrue(uap[0]["verify_readonly"])
        self.assertNotIn("verify_readonly", uap[-1])
        self.assertEqual(uap[-1]["after"], "u1")
        self.assertEqual(uap[-1]["filters"], uap[0]["filters"])
        self.assertEqual(len(got.items), 2)
        self.assertEqual(got.readonly_check, _OK_CHECK)
        self.assertEqual(got.timing, {"login_wait_ms": 1, "getsql_ms": 300, "read_ms": 7})

    def test_walk_route_page_cap_is_too_big(self) -> None:
        class _Endless:
            def __init__(self) -> None:
                self.n = 0

            def call(self, path: str, fields: dict) -> dict:
                self.n += 1
                return {"ok": True, "items": [], "next": "c" + str(self.n)}

        with self.assertRaises(TooBig):
            walk_route(Link(_Endless(), _CALL, clock=lambda: 0.0), "reports/dispatch_match", {})

    def test_walk_uap_too_big(self) -> None:
        with self.assertRaises(TooBig):
            walk_uap(_link(_Bridge(), cap=1), "SA[__]示例报表", "", {})


class RunPairTest(unittest.TestCase):
    def test_pair_passes_with_matching_sides(self) -> None:
        result = run_pair(_link(_Bridge()), _pair(), Ctx(Period(2026, 8)))
        self.assertEqual(result["status"], PASS, result)
        self.assertEqual(result["count"], {"mode": "equal", "ours": 2, "u8": 2, "status": PASS, "grain": ""})
        self.assertEqual(result["pages"], {"ours": 2, "u8": 2})

    def test_pair_fails_on_total_mismatch(self) -> None:
        bridge = _Bridge(rows=[[1, 1, 2.0, 10.0], [1, 2, 3.0, 9.0]])
        self.assertEqual(run_pair(_link(bridge), _pair(), Ctx(Period(2026, 8)))["status"], FAIL)

    def test_missing_sample_is_an_error_without_calls(self) -> None:
        bridge = _Bridge()
        result = run_pair(_link(bridge), _pair(needs=("inv",)), Ctx(Period(2026, 8)))
        self.assertEqual(result["status"], "skipped")
        self.assertEqual(bridge.calls, [])

    def test_bridge_error_records_code_only(self) -> None:
        class _Denied(_Bridge):
            def _uap(self, fields: dict) -> dict:
                raise U8CoError(403, "report_not_verified", "含编码 C900001 的消息")

        result = run_pair(_link(_Denied()), _pair(), Ctx(Period(2026, 8)))
        self.assertEqual(result["status"], "error")
        self.assertIn("403 report_not_verified", result["reason"])
        self.assertNotIn("C900001", result["reason"])


if __name__ == "__main__":
    unittest.main()
