"""销售出库按行生单参与组合写入（compose_sale_out）的登记、SQL 和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import compose_sale_out as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.compose_chains_sql import doc_exists_sql, head_table
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sql_shape import read_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.compose_registry import COMPOSE_ROUTE, FAIL_CODE, FAIL_PATH
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("compose-sale-out-lines", "compose-sale-out-lines-bin", "compose-sale-out-lines-neg", "compose-sale-out-lines-red")
_SPEC = CaseSpec("t", "t", (), (Step("custom"),), True)


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _rows(*values: str) -> str:
    return "".join(f"ROW:{value}\n" for value in values)


class _Bridge:
    """模拟桥与账套：组合生单并审核后有一张出库单，组合弃审并删除后没有；leak 表示失败的组合没有回滚干净。"""

    def __init__(self, binned: bool, leak: bool = False, bad_row: bool = False, refuse_undo: bool = False) -> None:
        self.binned, self.leak, self.bad_row, self.refuse_undo = binned, leak, bad_row, refuse_undo
        self.out = False
        self.composed: list[list[dict]] = []
        self.calls: list[tuple[str, str, str]] = []

    # ---- 桥 ----

    def call_raw(self, route: str, fields: dict) -> tuple[int, dict]:
        assert route == COMPOSE_ROUTE and fields["dry_run"] is False
        steps = fields["steps"]
        self.composed.append(steps)
        if steps[-1]["path"] == FAIL_PATH:
            self.out = self.leak
            detail = {"written_tables": ["dbo.RdRecord32", "dbo.DispatchLists"]}
            return 409, {"ok": False, "code": FAIL_CODE, "rolled_back": True, "detail": detail}
        if steps[0]["path"] == "vouchers/generate":
            self.out = True
            return 200, {"ok": True, "steps": [{"result": {"id": 5}}, {"result": {"id": 5}}]}
        if self.refuse_undo:
            return 409, {"ok": False, "code": "u8_rejected", "message": "拒绝", "rolled_back": True}
        self.out = False
        return 200, {"ok": True, "steps": [{"result": {"id": 5}}, {"result": {"deleted": True}}]}

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route.rsplit("/", 1)[1], fields["type"], fields.get("action", "")))
        if route.endswith("delete") and fields["type"] == "sale_out":
            self.out = False
        ids = {"sale_order": 1, "dispatch": 2}
        return {"ok": True, "id": ids.get(fields["type"], fields.get("id"))}

    # ---- 账套 ----

    def sql(self, _env: object, query: str, _label: str) -> str:
        for key, answer in self._answers():
            if key in query:
                return answer
        raise AssertionError("没有准备回答：" + query[:160])

    def _answers(self) -> list[tuple[str, str]]:
        moved = 1 if self.out else 0
        lines = [f"21|11|W1|2.0000|{moved}.0000"] + ([] if self.binned else ["22|12|W1|1.0000|0.0000"])
        row = f"21|{2 if self.bad_row else 1}.0000|W1|{1 if self.binned else 0}"
        return [
            ("CROSS APPLY (SELECT TOP (1) s.cPosCode", _rows("C1|ST|D1|P1|I1|W1|A1|5.0000|") if self.binned else ""),
            ("JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock", _rows("C1|ST|D1|P1|I1|W1")),
            ("sys.partitions", _rows("dbo.RdRecord32|10", "dbo.DispatchLists|10")),
            ("CHECKSUM_AGG", _rows("dbo.RdRecord32|10|1", "dbo.DispatchLists|10|1")),
            ("SELECT DISTINCT b.ID", _rows("5") if self.out else ""),
            ("cHandler", _rows("操作员甲|2026-12-14 00:00:00")),
            ("rdrecords32 AS b WHERE b.ID = 5", _rows(row)),
            ("InvPositionSum AS p", _rows(f"{5 - moved}.0000")),
            ("CurrentStock AS c", _rows(f"{9 - moved}.0000")),
            ("CONVERT(varchar(20), x.iDLsID) + N'|'", _rows(*lines)),
            ("DispatchLists", _rows("21")),
            ("SO_SODetails", _rows("11") if self.binned else _rows("11", "12")),
        ]


def _run(op, bridge: _Bridge) -> tuple[str, str]:
    env = SimpleNamespace(
        ctx=SimpleNamespace(), client=bridge, operator=SimpleNamespace(acc="801", year="2026", code="op001", password="pw"),
        operator_name="操作员甲", year="2026", today="2026-12-14", bag={},
    )
    with mock.patch.object(sp, "run_guarded", bridge.sql), mock.patch.object(m, "run_guarded", bridge.sql):
        return op(env, _SPEC, _SPEC.steps[0])


class RegistryTests(unittest.TestCase):
    def test_registered_with_ops_tags_and_coverage(self) -> None:
        names = known_names()
        cases = m.compose_sale_out_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            self.assertEqual(names.count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
            self.assertIn(COMPOSE_ROUTE, spec.routes)
            self.assertIn("stock", auto_tags(spec))
            self.assertIn(spec.name, select_changed(["co/bridge/src/ComposeRegistry.cs"], list(names)))

    def test_sql_passes_guard(self) -> None:
        self.assertEqual(head_table("sale_out"), "dbo.RdRecord32")
        for query in (doc_exists_sql("sale_out", 5), read_sql("rd32", "5")):
            self.assertEqual(sql_block_reason(query), "", query)


class PositiveTests(unittest.TestCase):
    def test_plain_generates_and_undoes_in_two_transactions(self) -> None:
        bridge = _Bridge(binned=False)
        status, detail = _run(m.compose_sale_out_lines, bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([[step["path"] for step in steps] for steps in bridge.composed],
                         [["vouchers/generate", "vouchers/verify"], ["vouchers/verify", "vouchers/delete"]])
        self.assertEqual(bridge.composed[0][0]["body"]["lines"], [{"source_line_id": 21, "quantity": 1}])
        self.assertEqual(bridge.composed[0][1]["body"]["id"], {"$ref": "rd.id"})
        self.assertNotIn(("delete", "sale_out", ""), bridge.calls)

    def test_binned_line_carries_position(self) -> None:
        bridge = _Bridge(binned=True)
        status, detail = _run(m.compose_sale_out_lines_bin, bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(bridge.composed[0][0]["body"]["lines"][0]["cposition"], "A1")

    def test_wrong_row_or_refused_undo_fails_and_cleans_up(self) -> None:
        for bridge in (_Bridge(binned=False, bad_row=True), _Bridge(binned=False, refuse_undo=True)):
            status, _detail = _run(m.compose_sale_out_lines, bridge)
            self.assertEqual(status, "FAIL")
            self.assertLess(bridge.calls.index(("verify", "sale_out", "unverify")), bridge.calls.index(("delete", "sale_out", "")))

    def test_no_sample_is_not_applicable(self) -> None:
        self.assertEqual(_run(m.compose_sale_out_lines_bin, _Bridge(binned=False))[0], "N/A")


class _RedBridge(_Bridge):
    """退货单 3 的一行 23：按行生成后有一张 −1 的出库单 5；蓝字出库单 4 已审核。"""

    def __init__(self) -> None:
        super().__init__(binned=False)

    def call(self, route: str, fields: dict) -> dict:
        payload = super().call(route, fields)
        return {**payload, "id": {"sale_return": 3, "sale_out": 4}.get(fields["type"], payload["id"])}

    def _answers(self) -> list[tuple[str, str]]:
        moved = 1 if self.out else 0
        red = [
            ("rdrecords32 AS b WHERE b.ID = 5", _rows("23|-1.0000|W1|0")),
            ("CurrentStock AS c", _rows(f"{7 + moved}.0000")),
            ("CONVERT(varchar(20), x.iDLsID) + N'|'", _rows(f"23|11|W1|-2.0000|-{moved}.0000")),
            ("MIN(x.iDLsID)", _rows("23")),
        ]
        # 挑单也含 CurrentStock，放在前面。
        return [super()._answers()[1], *red, *super()._answers()]


class RedTests(unittest.TestCase):
    def test_part_of_a_return_in_two_transactions(self) -> None:
        bridge = _RedBridge()
        status, detail = _run(m.compose_sale_out_lines_red, bridge)
        self.assertEqual(status, "PASS", detail)
        body = bridge.composed[0][0]["body"]
        self.assertEqual((body["id"], body["source_type"]), (3, "sale_return"))
        self.assertEqual(body["lines"], [{"source_line_id": 23, "quantity": 1}])
        self.assertEqual([[step["path"] for step in steps] for steps in bridge.composed],
                         [["vouchers/generate", "vouchers/verify"], ["vouchers/verify", "vouchers/delete"]])
        undone = [call for call in bridge.calls if call[0] == "delete"]
        self.assertEqual([call[1] for call in undone], ["sale_return", "sale_out", "dispatch", "sale_order"])


class NegativeTests(unittest.TestCase):
    def test_rolled_back_twice_with_and_without_bins(self) -> None:
        for binned in (True, False):
            bridge = _Bridge(binned=binned)
            status, detail = _run(m.compose_sale_out_lines_neg, bridge)
            self.assertEqual(status, "PASS", detail)
            self.assertEqual(len(bridge.composed), 2)
            self.assertEqual(bridge.composed[0][-1]["path"], FAIL_PATH)

    def test_leftover_document_fails_and_is_dropped(self) -> None:
        bridge = _Bridge(binned=True, leak=True)
        status, detail = _run(m.compose_sale_out_lines_neg, bridge)
        self.assertEqual(status, "FAIL")
        self.assertIn("回滚后应为", detail)
        self.assertIn(("delete", "sale_out", ""), bridge.calls)


if __name__ == "__main__":
    unittest.main()
