"""对账命令（co/e2e/reconcile*）：配对表完整性、测试账套守卫、通道锁、内部核对和报告。全部离线。"""

from __future__ import annotations

import contextlib
import io
import json
import re
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from co.client.u8co_client import U8Call
from co.client.u8co_errors import U8CoError
from co.e2e import reconcile, settings
from co.e2e.cases import Operator
from co.e2e.lanelock import session_lock
from co.e2e.reconcile_fetch import Link
from co.e2e.reconcile_internal import detail_sums, dry_body, identity_diff, run_arap_pending, summary_cells
from co.e2e.reconcile_model import Ctx, Period
from co.e2e.reconcile_pairs import FUNDS_DAILY_PAIR
from co.e2e.reconcile_pairs_more import (
    ALL_PAIRS,
    INTERNALS,
    NO_COUNTERPART,
    all_ids,
    covered_routes,
    find_pair,
    resolve,
)
from co.e2e.reconcile_report import build_doc, render_markdown, write_outputs
from co.e2e.reconcile_run import run_pair
from co.e2e.tests import support

_ROOT = Path(__file__).resolve().parents[3]
_CALL = U8Call("802", "2026", "op001", "pw-placeholder-123", "2026-09-30")
# 新增的报表路由：每条都要有配对、内部核对或「没有 U8 对应报表」的标记。
NEW_ROUTES = (
    "dispatch_match", "ia_journal", "ia_ledger", "ia_en_summary", "mo_lines", "cost_finished", "cost_wip",
    "bank_diary", "cash_diary", "funds_daily", "cash_flow_detail", "cash_flow_vouchers", "cash_flow",
    "arap_pending_vouchers", "options", "sales_otif",
)
_SAMPLES = {"inv": "示例存货A", "bank_code": "示例科目B", "cash_code": "示例科目C"}


def _lane_file(tmp: Path) -> Path:
    data = support.lane_dict("802")
    data["report"] = {"dir": str(tmp / "e2e-runs-802")}
    path = tmp / "lane-802.json"
    path.write_text(json.dumps(data), encoding="utf-8")
    return path


class PairTableTest(unittest.TestCase):
    def test_ids_unique_and_resolvable(self) -> None:
        ids = all_ids()
        self.assertEqual(len(ids), len(set(ids)))
        self.assertEqual(resolve(["cost_wip", "cost_finished", "cost_wip"]), ["cost_finished", "cost_wip"])
        with self.assertRaises(ValueError):
            resolve(["no_such_pair"])

    def test_every_new_route_is_covered(self) -> None:
        missing = [name for name in NEW_ROUTES if name not in covered_routes()]
        self.assertEqual(missing, [])

    def test_new_routes_named_in_docs_are_covered(self) -> None:
        text = "\n".join(path.read_text(encoding="utf-8") for path in sorted((_ROOT / "docs" / "ref" / "reports").glob("*.md")))
        named = set(re.findall(r"^(?:GET|POST) reports/([a-z_/]+)$", text, re.M)) | set(re.findall(r"`reports/([a-z_/]+)`", text))
        for name in NEW_ROUTES:
            if name in named:
                self.assertIn(name, covered_routes(), name)

    def test_no_counterpart_does_not_overlap_pairs(self) -> None:
        paired = {pair.route.split("reports/", 1)[-1] for pair in ALL_PAIRS}
        self.assertEqual(paired & {mark.route for mark in NO_COUNTERPART}, set())

    def test_builders_and_metadata(self) -> None:
        ctx = Ctx(Period(2026, 8), dict(_SAMPLES))
        for pair in ALL_PAIRS:
            with self.subTest(pair=pair.id):
                self.assertIsInstance(pair.params(ctx), dict)
                self.assertIsInstance(pair.filters(ctx), dict)
                self.assertTrue(pair.report and pair.family and pair.route.startswith("reports/"))
                self.assertEqual(len(pair.keys), len(pair.u8_keys))
                self.assertNotIn("password", pair.params(ctx))
        for item in INTERNALS:
            self.assertTrue(item.routes)

    def test_proven_filter_items_are_exact(self) -> None:
        ctx = Ctx(Period(2026, 8), dict(_SAMPLES))
        self.assertEqual(find_pair("dispatch_match").filters(ctx), {"dDate": ["2026-08-01", "2026-08-31"]})
        self.assertEqual(set(find_pair("ia_journal").filters(ctx)), {"dVouDate", "vouEstate"})
        cost = find_pair("cost_finished").filters(ctx)
        self.assertEqual(cost["iperiod"], ["202608", "202608"])
        self.assertEqual(set(cost), {"iperiod", "iShowType", "iCbxx", "iRevertWay"})
        ledger = find_pair("ia_ledger").filters(ctx)
        self.assertEqual(set(ledger), {"A.cInvCode", "A.imonth", "CostItem"})
        self.assertEqual(find_pair("gl_detail").filters(ctx)["month"], ["2026.08", "2026.08"])
        self.assertEqual(find_pair("stock_summary_ia").filters(ctx)["vouEstate"], "已记账单据")
        self.assertEqual(find_pair("mo_lines").params(ctx)["status"], ["open"])
        self.assertIsNone(find_pair("funds_daily"))
        funds = FUNDS_DAILY_PAIR.filters(ctx)
        self.assertEqual((funds["bvouch"], funds["bvis"]), ("0", "1"))


class GuardTest(unittest.TestCase):
    def tearDown(self) -> None:
        support.reset()

    def test_account_refusal(self) -> None:
        cfg = support.lane_config("802")
        ok = Operator("802", "2026", "op001", "pw")
        self.assertEqual(reconcile.account_refusal(cfg, ok, {"read_only_accounts": ["803"]}), "")
        self.assertIn("只读账套", reconcile.account_refusal(cfg, ok, {"read_only_accounts": ["802"]}))
        other = Operator("803", "2026", "op001", "pw")
        self.assertIn("测试账套", reconcile.account_refusal(cfg, other, {}))

    def test_marker_refusal(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cfg = settings.load_lane(_lane_file(Path(tmp)))
            settings.use(cfg)
            Path(cfg.report_dir).mkdir(parents=True)
            self.assertEqual(reconcile.marker_refusal(), "")
            (Path(cfg.report_dir) / "session.json").write_text('{"owner": "run"}', encoding="utf-8")
            self.assertIn("回归运行", reconcile.marker_refusal())

    def test_read_only_account_is_refused_before_any_report_call(self) -> None:
        class _Client:
            calls: list = []

            def __init__(self, *_args, **_kwargs) -> None:
                pass

            def health(self) -> dict:
                return {"read_only_accounts": ["802"]}

            def call(self, path: str, fields: dict) -> dict:
                _Client.calls.append(path)
                return {}

        args = reconcile._parser().parse_args(["--lane", "x", "--all"])
        with tempfile.TemporaryDirectory() as tmp, \
                mock.patch.object(reconcile, "load_operator", return_value=Operator("802", "2026", "op001", "pw")), \
                mock.patch.object(reconcile, "read_service_secret", return_value="ab" * 32), \
                mock.patch.object(reconcile, "U8CoClient", _Client):
            cfg = settings.load_lane(_lane_file(Path(tmp)))
            settings.use(cfg)
            with self.assertRaises(reconcile.Refused):
                reconcile.run_lane(args, "l802", cfg, ["dispatch_match"])
        self.assertEqual(_Client.calls, [])

    def test_lane_lock_is_held_exclusively_during_run(self) -> None:
        seen: list = []

        def fake_run(args, label, cfg, ids) -> dict:
            with self.assertRaises(RuntimeError):
                with session_lock(False):
                    pass
            seen.append(label)
            return build_doc({"lane": label, "period": "2026-08"}, [])

        with tempfile.TemporaryDirectory() as tmp, mock.patch.object(reconcile, "run_lane", fake_run), \
                contextlib.redirect_stdout(io.StringIO()):
            path = _lane_file(Path(tmp))
            args = reconcile._parser().parse_args(["--lane", "l802=" + str(path), "--all", "--out", tmp + "/out"])
            code = reconcile.lane_main(args, "l802=" + str(path), ["dispatch_match"], False)
            self.assertTrue((Path(tmp) / "out" / "reconcile.json").is_file())
        self.assertEqual(code, 0)
        self.assertEqual(seen, ["l802"])

    def test_cli_usage(self) -> None:
        with contextlib.redirect_stdout(io.StringIO()) as out:
            self.assertEqual(reconcile.main(["--list"]), 0)
        self.assertIn("dispatch_match", out.getvalue())
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(reconcile.main(["--all"]), 2)
            self.assertEqual(reconcile.main(["--lane", "a=b", "--all", "--pair", "ia_journal"]), 2)
            self.assertEqual(reconcile.main(["--lane", "a=b", "--all", "--period", "2026-13"]), 2)
            self.assertEqual(reconcile.main(["--lane", "a=b", "--all", "--set", "wh=1"]), 2)


class _ArapBridge:
    def __init__(self, bill_count: int, reject_id: int) -> None:
        self.calls: list[tuple[str, dict]] = []
        self.bill_count = bill_count
        self.reject_id = reject_id

    def call(self, path: str, fields: dict) -> dict:
        self.calls.append((path, dict(fields)))
        if path == "/v1/reports/arap_pending_vouchers":
            items = [
                {"voucherable": True, "route": "arap/voucher", "kind": "sale_invoice", "id": 11},
                {"voucherable": True, "route": "arap/process/voucher", "cancel_no": "P0001", "kind": None, "id": None},
                {"voucherable": False, "route": None, "kind": "x", "id": 12},
            ]
            return {"ok": True, "items": items, "next": None, "counts": {"bill": 1}}
        if path == "/v1/reports/close_check":
            checks = [{"item": "unvouchered_ar", "count": self.bill_count}, {"item": "unvouchered_ap", "count": 1}]
            return {"ok": True, "checks": checks}
        if fields.get("id") == self.reject_id:
            raise U8CoError(409, "already_vouchered", "已制单")
        return {"ok": True, "dry_run": True}


class InternalTest(unittest.TestCase):
    def test_cash_flow_identity(self) -> None:
        detail = detail_sums([{"item": "01", "period": 8, "amount": 10.004}, {"item": "01", "period": 8, "amount": 5},
                              {"item": "02", "period": 8, "amount": -3}])
        summary = summary_cells([{"code": "01", "periods": {"8": 15.0}}, {"code": "03", "periods": {"8": 0}}])
        self.assertEqual(identity_diff(detail, summary), [{"item": "02", "period": 8, "detail": -3.0, "summary": 0.0}])

    def test_dry_body_mapping(self) -> None:
        bill = {"voucherable": True, "route": "arap/voucher", "kind": "sale_invoice", "id": 5}
        route, body = dry_body(_CALL, "AR", bill)
        self.assertEqual(route, "arap/voucher")
        self.assertEqual((body["type"], body["id"], body["flag"], body["dry_run"]), ("sale_invoice", 5, "AR", True))
        route, body = dry_body(_CALL, "AP", {"voucherable": True, "route": "arap/process/voucher", "cancel_no": "P1"})
        self.assertEqual((route, body["cancel_nos"], body["dry_run"]), ("arap/process/voucher", ["P1"], True))
        self.assertIsNone(dry_body(_CALL, "AR", {"voucherable": False, "route": None}))

    def test_arap_pending_pass_and_fail(self) -> None:
        bridge = _ArapBridge(bill_count=1, reject_id=-1)
        link = Link(bridge, _CALL, clock=lambda: 0.0)
        result = run_arap_pending(link, Period(2026, 9))
        self.assertEqual(result["status"], "pass", result)
        dry = [fields for path, fields in bridge.calls if path in ("/v1/arap/voucher", "/v1/arap/process/voucher")]
        self.assertEqual(len(dry), 4)
        self.assertTrue(all(fields["dry_run"] is True for fields in dry))
        failing_link = Link(_ArapBridge(bill_count=2, reject_id=11), _CALL, clock=lambda: 0.0)
        failing = run_arap_pending(failing_link, Period(2026, 9))
        self.assertEqual(failing["status"], "fail")
        self.assertEqual(failing["flags"]["AR"]["count_status"], "fail")
        self.assertEqual(failing["flags"]["AR"]["dry_run"]["rejected_count"], 1)

    def test_exchange_gain_batches_are_not_dry_run(self) -> None:
        class _Gain(_ArapBridge):
            def call(self, path: str, fields: dict) -> dict:
                page = super().call(path, fields)
                if path == "/v1/reports/arap_pending_vouchers":
                    page["items"] = [{"voucherable": True, "route": "arap/process/voucher", "proc_style": "9M",
                                      "cancel_no": "G0001"}]
                return page

        bridge = _Gain(bill_count=1, reject_id=-1)
        result = run_arap_pending(Link(bridge, _CALL, clock=lambda: 0.0), Period(2026, 9))
        self.assertEqual(result["flags"]["AR"]["dry_run"]["needs_pl_code"], 1)
        self.assertEqual(result["flags"]["AR"]["dry_run"]["tried"], 0)
        self.assertFalse(any(path == "/v1/arap/process/voucher" for path, _ in bridge.calls))

    def test_dry_cap_limits_calls(self) -> None:
        bridge = _ArapBridge(bill_count=1, reject_id=-1)
        result = run_arap_pending(Link(bridge, _CALL, clock=lambda: 0.0), Period(2026, 9), cap=1)
        self.assertEqual(result["flags"]["AR"]["dry_run"]["not_tried"], 1)


class ReportTest(unittest.TestCase):
    def test_samples_never_reach_the_report(self) -> None:
        class _Bridge:
            def call(self, path: str, fields: dict) -> dict:
                if path == "/v1/reports/uap/run":
                    return {"ok": True, "columns": [{"name": "R_Qty"}], "rows": [[1]], "next": None,
                            "readonly_check": {"ok": True}}
                return {"ok": True, "items": [{"inv_code": _SAMPLES["inv"]}], "period_in_qty": 1, "next": None}

        ctx = Ctx(Period(2026, 8), dict(_SAMPLES))
        result = run_pair(Link(_Bridge(), _CALL, clock=lambda: 0.0), find_pair("ia_ledger"), ctx)
        doc = build_doc({"lane": "l802", "period": "2026-08", "samples": {"inv": "已取样"}}, [result])
        text = json.dumps(doc, ensure_ascii=False) + render_markdown(doc)
        self.assertNotIn(_SAMPLES["inv"], text)
        self.assertEqual(doc["families"]["USCASCReport.clsIaSubsidiaryRpt"]["ok"], True)

    def test_families_and_outputs(self) -> None:
        results = [
            {"id": "a", "status": "pass", "family": "F1", "readonly": {"ok": True, "status": "pass"}},
            {"id": "b", "status": "unmapped", "family": "F1", "readonly": {"ok": False, "status": "fail"}},
            {"id": "c", "status": "error", "family": "F2"},
            {"id": "d", "status": "pass", "internal": True, "title": "内部", "detail": {"diff_count": 0}},
        ]
        doc = build_doc({"lane": "l802", "period": "2026-08"}, results)
        self.assertEqual(doc["verdict"], "fail")
        self.assertEqual(doc["families"], {"F1": {"ok": False, "pairs": ["a", "b"]}})
        with tempfile.TemporaryDirectory() as tmp:
            json_path, md_path = write_outputs(Path(tmp) / "run", doc)
            self.assertIn("F1：未通过", md_path.read_text(encoding="utf-8"))
            self.assertEqual(json.loads(json_path.read_text(encoding="utf-8"))["summary"]["pass"], 2)


if __name__ == "__main__":
    unittest.main()
