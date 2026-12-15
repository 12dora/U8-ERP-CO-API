"""CRM 组合写入链路用例的登记、分片、SQL 守卫、walk+parity 与正负例执行。不连服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_errors import U8CoStateMismatch
from co.e2e import shard_assign
from co.e2e.casespec import compose_chains, ops_run, parity, runner
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.compose_chains_sql import count_after_sql, dispatch_memo_sql, doc_exists_sql, head_table, max_id_sql
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.picks import pick_keys
from co.e2e.casespec.tags import auto_tags
from co.e2e.compose_registry import COMPOSE_ROUTE, FAIL_CODE, FAIL_PATH
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"
_EXPECTED_NAMES = (
    "compose-chain-order",
    "compose-chain-order-neg",
    "compose-chain-dispatch",
    "compose-chain-dispatch-neg",
    "compose-chain-invoice",
    "compose-chain-invoice-neg",
    "compose-chain-invoice-undo",
    "compose-chain-invoice-undo-neg",
    "compose-chain-order-void",
    "compose-chain-order-void-neg",
    "compose-chain-dispatch-void",
    "compose-chain-dispatch-void-neg",
    "compose-chain-dispatch-audit",
    "compose-chain-dispatch-audit-neg",
    "compose-chain-sample-out",
    "compose-chain-sample-out-neg",
)


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class FakeChainClient:
    """记录组合与单路由调用，并模拟 live 单据集供 vouchers/parity 核对。"""

    def __init__(self, raw_replies: list[tuple[int, dict]], call_replies: list[dict] | None = None, parity_bad: bool = False) -> None:
        self.raw_replies = list(raw_replies)
        self.call_replies = list(call_replies or [])
        self.raw_calls: list[tuple[str, dict]] = []
        self.calls: list[tuple[str, dict]] = []
        self.live: set[tuple[str, int]] = set()
        self.parity_bad = parity_bad

    def call_raw(self, route: str, fields: dict) -> tuple[int, dict]:
        self.raw_calls.append((route, fields))
        status, payload = self.raw_replies.pop(0)
        if status == 200 and payload.get("ok") is True and payload.get("steps"):
            step0 = fields["steps"][0]
            kind = step0["body"].get("type", "")
            doc_id = (payload["steps"][0].get("result") or {}).get("id")
            if kind and isinstance(doc_id, int):
                self.live.add((kind, doc_id))
        return status, payload

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, fields))
        if route == parity.PARITY:
            kind = fields["type"]
            missing = [doc for doc in fields["ids"] if (kind, doc) not in self.live]
            items = [{"id": doc, "violations": [{"rule": "P1", "column": "c", "expected": "1", "actual": "2"}] if self.parity_bad else []} for doc in fields["ids"] if doc not in missing]
            return {"ok": True, "items": items, "missing": missing}
        reply = self.call_replies.pop(0)
        if isinstance(reply, Exception):
            raise reply
        if route == "/v1/vouchers/delete" and reply.get("deleted") is True:
            self.live.discard((fields.get("type", ""), fields.get("id", 0)))
        return reply


def _env(client: FakeChainClient, bag: dict[str, str]) -> SimpleNamespace:
    op = SimpleNamespace(acc="801", year="2026", code="op001", password="pw")
    return SimpleNamespace(
        ctx=SimpleNamespace(stop=SimpleNamespace(is_set=lambda: False)),
        client=client,
        operator=op,
        today="2026-12-14",
        year="2026",
        bag=dict(bag),
        made={},
        operator_name="操作员甲",
        focus="",
        last_code="",
        sql_n=0,
        parity_docs=[],
    )


def _neg_fail(tables: list[str]) -> tuple[int, dict]:
    return (409, {"ok": False, "code": FAIL_CODE, "message": "fail", "rolled_back": True, "detail": {"written_tables": tables}})


class ChainWiringTests(unittest.TestCase):
    def test_catalog_ops_needs_tags_and_coverage(self) -> None:
        names = known_names()
        cases = {spec.name: spec for spec in build_cases({})}
        keys = set(pick_keys())
        self.assertEqual(tuple(spec.name for spec in compose_chains.compose_chain_cases()), _EXPECTED_NAMES)
        self.assertTrue(ops_run.has_op("compose_chain"))
        picked = select_changed(["co/bridge/src/ComposeRun.cs"], list(names))
        for name in _EXPECTED_NAMES:
            self.assertEqual(names.count(name), 1, name)
            spec = cases[name]
            self.assertFalse(spec.optional, name)
            self.assertTrue(spec.needs, name)
            self.assertIn(COMPOSE_ROUTE, spec.routes, name)
            for need in spec.needs:
                self.assertIn(need, keys, name)
            self.assertTrue(any(tag.startswith("new:") for tag in auto_tags(spec)), name)
            self.assertIn(name, picked, name)

    def test_shards_register_all_chain_cases(self) -> None:
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        doc = json.loads(_SHARDS.read_text(encoding="utf-8"))
        for name in _EXPECTED_NAMES:
            # ref 通道跑的是正式桥：负例依赖只对测试账套开放的 compose/fail 步骤，按设计 403，只在测试通道跑。
            if name.endswith("-neg"):
                self.assertNotIn(name, doc["lanes"]["ref"], name)
            else:
                self.assertIn(name, doc["lanes"]["ref"], name)
            self.assertIn(name, doc["lane_classes"]["prod"]["everywhere"], name)
        assign = shard_assign.load(_SHARDS)
        planned = shard_assign.plan(assign, known_names(), {label: label for label in assign.labels()})
        self.assertEqual(shard_assign.completeness(planned, known_names()), [])
        # 以规划结果为准：没登记归属线的用例会落到缺省线（ref），只查登记表看不出来。
        detail = shard_assign.plan_detail(assign, list(known_names()), {label: label for label in assign.labels()})
        for name in _EXPECTED_NAMES:
            if name.endswith("-neg"):
                self.assertNotIn(name, detail.cases["ref"], name)
                self.assertNotEqual(detail.owner.get(name), "ref", name)

    def test_chain_sql_helpers_pass_guard(self) -> None:
        for kind in ("sale_order", "dispatch", "sale_invoice", "other_out"):
            self.assertTrue(head_table(kind).startswith("dbo."))
            for sql in (max_id_sql(kind), count_after_sql(kind, 10), doc_exists_sql(kind, 10)):
                self.assertEqual(sql_block_reason(sql), "", sql)
                self.assertIn("ROW:", sql)
        self.assertEqual(sql_block_reason(dispatch_memo_sql(10)), "")
        with self.assertRaises(ValueError):
            doc_exists_sql("sale_order", 0)
        with self.assertRaises(ValueError):
            max_id_sql("unknown")


class ChainExecutionTests(unittest.TestCase):
    def _case(self, name: str):
        return next(spec for spec in compose_chains.compose_chain_cases() if spec.name == name)

    def test_order_positive_through_walk_checks_parity_before_cleanup(self) -> None:
        bag = {"sale_master": "C01|01|D01|P01|INV01|1|10|13|2026-12-18"}
        pos_spec = self._case("compose-chain-order")
        ok = (200, {"ok": True, "steps": [{"path": "vouchers/create", "result": {"ok": True, "id": 501}}, {"path": "vouchers/verify", "result": {"ok": True}}]})
        client = FakeChainClient([ok], [{"ok": True}, {"ok": True, "deleted": True}])
        env = _env(client, bag)
        answers = iter(["ROW:操作员甲|2026-12-14 00:00:00\n", "ROW:0|0\n"])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(answers)):
            status, detail = runner.walk(env, pos_spec)
        self.assertEqual(status, "PASS", detail)
        # parity 必须在 cleanup 之前被调用，且单据当时仍然存在（不报 missing）。
        self.assertEqual([route for route, _ in client.calls], [parity.PARITY, "/v1/vouchers/verify", "/v1/vouchers/delete"])
        self.assertEqual(client.raw_calls[0][1]["steps"][1]["body"]["id"], {"$ref": "doc.id"})

    def test_parity_failure_triggers_compensation_cleanup_in_judge_one(self) -> None:
        bag = {"login": "1", "sale_master": "C01|01|D01|P01|INV01|1|10|13|2026-12-18"}
        pos_spec = self._case("compose-chain-order")
        ok = (200, {"ok": True, "steps": [{"path": "vouchers/create", "result": {"ok": True, "id": 502}}, {"path": "vouchers/verify", "result": {"ok": True}}]})
        client = FakeChainClient([ok], [{"ok": True}, {"ok": True, "deleted": True}], parity_bad=True)
        env = _env(client, bag)
        with mock.patch.object(compose_chains, "run_guarded", return_value="ROW:操作员甲|2026-12-14 00:00:00\n"):
            status, detail = runner.judge_one(env, pos_spec)
        self.assertEqual(status, "FAIL")
        self.assertIn("parity：", detail)
        self.assertEqual([route for route, _ in client.calls], [parity.PARITY, "/v1/vouchers/verify", "/v1/vouchers/delete"])

    def test_order_negative_two_pass_proof_and_leak_returns_fail_not_crash(self) -> None:
        bag = {"sale_master": "C01|01|D01|P01|INV01|1|10|13|2026-12-18"}
        neg_spec = self._case("compose-chain-order-neg")
        fail = _neg_fail(["dbo.SO_SOMain", "dbo.SO_SODetails"])
        neg_client = FakeChainClient([fail, fail])
        neg_answers = iter([
            "ROW:500\n",
            "ROW:dbo.SO_SOMain|10\nROW:dbo.SO_SODetails|20\n",
            "ROW:dbo.SO_SOMain|10|1\nROW:dbo.SO_SODetails|20|2\n",
            "ROW:dbo.SO_SOMain|10|1\nROW:dbo.SO_SODetails|20|2\n",
            "ROW:0|0\n",
        ])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(neg_answers)):
            status, detail = compose_chains.compose_chain_op(_env(neg_client, bag), neg_spec, neg_spec.steps[0])
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(neg_client.raw_calls[0][1]["steps"][-1]["path"], FAIL_PATH)
        # 副表校验和变化（如 CurrentStock 泄漏）或缺少主表，应返回 FAIL 而非抛异常炸穿运行。
        leak_client = FakeChainClient([fail, fail])
        leak_answers = iter([
            "ROW:500\n",
            "ROW:dbo.SO_SOMain|10\nROW:dbo.SO_SODetails|20\n",
            "ROW:dbo.SO_SOMain|10|1\nROW:dbo.SO_SODetails|20|2\n",
            "ROW:dbo.SO_SOMain|10|1\nROW:dbo.SO_SODetails|21|9\n",
        ])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(leak_answers)):
            st_leak, det_leak = compose_chains.compose_chain_op(_env(leak_client, bag), neg_spec, neg_spec.steps[0])
        self.assertEqual(st_leak, "FAIL")
        self.assertIn("rollback_leak", det_leak)
        # written_tables 不含主表时返回 FAIL。
        no_head = _neg_fail(["dbo.OtherTbl"])
        with mock.patch.object(compose_chains, "run_guarded", return_value="ROW:500\n"):
            st_nh, det_nh = compose_chains.compose_chain_op(_env(FakeChainClient([no_head]), bag), neg_spec, neg_spec.steps[0])
        self.assertEqual(st_nh, "FAIL")
        self.assertIn("dbo.SO_SOMain", det_nh)

    def test_invoice_undo_stale_returns_na_for_pos_and_neg(self) -> None:
        bag = {"inv_src": "88", "inv_src_line": "8801"}
        stale = (409, {"ok": False, "code": "state_mismatch", "message": "U8 未回退发货单的已复核开票数量", "rolled_back": True})
        for case_name in ("compose-chain-invoice-undo", "compose-chain-invoice-undo-neg"):
            spec = self._case(case_name)
            client = FakeChainClient([stale], [{"ok": True, "id": 700}, {"ok": True}, {"ok": True}, {"ok": True, "deleted": True}])
            answers = iter(["ROW:0.0000\n", "ROW:1.0000\n", "ROW:1|1\n", "ROW:1.0000\n", "ROW:1|1\n", "ROW:操作员甲\n", "ROW:1.0000\n"])
            with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(answers)):
                status, detail = compose_chains.compose_chain_op(_env(client, bag), spec, spec.steps[0])
            self.assertEqual(status, "N/A", detail)
            self.assertIn("残留", detail)

    def test_void_negative_catches_line_leak_and_dispatch_audit_pos_neg(self) -> None:
        bag = {"sale_master": "C01|01|D01|P01|INV01|1|10|13|2026-12-18"}
        void_neg = self._case("compose-chain-order-void-neg")
        fail = _neg_fail(["dbo.SO_SOMain"])
        v_client = FakeChainClient([fail, fail], [{"ok": True, "id": 601}, {"ok": True}, {"ok": True}, {"ok": True, "deleted": True}])
        # 回滚前 1|2，回滚后表体丢了一行变成 1|1 → 必须判 FAIL。
        v_answers = iter(["ROW:1|2\n", "ROW:dbo.SO_SOMain|5\n", "ROW:dbo.SO_SOMain|5|1\n", "ROW:dbo.SO_SOMain|5|1\n", "ROW:1|1\n"])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(v_answers)):
            st, det = compose_chains.compose_chain_op(_env(v_client, bag), void_neg, void_neg.steps[0])
        self.assertEqual(st, "FAIL")
        self.assertIn("1|2", det)

        # dispatch_audit 正例两步 + 负例两轮校验和。
        dbag = {"so_ship": "60", "so_ship_line": "601", "so_ship_wh": "01"}
        pos_spec = self._case("compose-chain-dispatch-audit")
        ok = (200, {"ok": True, "steps": [{"path": "vouchers/update", "result": {"ok": True}}, {"path": "vouchers/verify", "result": {"ok": True}}]})
        p_client = FakeChainClient([ok], [{"ok": True, "id": 900}, {"ok": True}, {"ok": True, "deleted": True}])
        p_answers = iter(["ROW:原备注\n", "ROW:CO组合审核\n", "ROW:操作员甲|2026-12-14 00:00:00\n", "ROW:0|0\n"])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(p_answers)):
            st_p, det_p = runner.walk(_env(p_client, dbag), pos_spec)
        self.assertEqual(st_p, "PASS", det_p)

        neg_spec = self._case("compose-chain-dispatch-audit-neg")
        dfail = _neg_fail(["dbo.DispatchList", "dbo.CurrentStock"])
        n_client = FakeChainClient([dfail, dfail], [{"ok": True, "id": 901}, {"ok": True, "deleted": True}])
        n_answers = iter([
            "ROW:原备注\n",
            "ROW:dbo.DispatchList|3\nROW:dbo.CurrentStock|9\n",
            "ROW:dbo.DispatchList|3|1\nROW:dbo.CurrentStock|9|2\n",
            "ROW:dbo.DispatchList|3|1\nROW:dbo.CurrentStock|9|2\n",
            "ROW:原备注\n",
            "ROW:|\n",
        ])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(n_answers)):
            st_n, det_n = compose_chains.compose_chain_op(_env(n_client, dbag), neg_spec, neg_spec.steps[0])
        self.assertEqual(st_n, "PASS", det_n)

    def test_invoice_positive_checks_cleanup_and_reports_stale_note(self) -> None:
        bag = {"inv_src": "88", "inv_src_line": "8801"}
        spec = self._case("compose-chain-invoice")
        ok = (200, {"ok": True, "steps": [{"path": "vouchers/generate", "result": {"ok": True, "id": 710}}, {"path": "vouchers/verify", "result": {"ok": True}}]})
        # 删除遇 409 state_mismatch 时不再静默吞掉，而是通过 observe 保留备注。
        stale_del = U8CoStateMismatch(409, "state_mismatch", "残留")
        client = FakeChainClient([ok], [{"ok": True}, stale_del])
        answers = iter(["ROW:0.0000\n", "ROW:1.0000\n", "ROW:操作员甲\n", "ROW:1.0000\n"])
        with mock.patch.object(compose_chains, "run_guarded", side_effect=lambda *_a: next(answers)):
            status, detail = runner.walk(_env(client, bag), spec)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("留待快照还原", detail)


if __name__ == "__main__":
    unittest.main()
