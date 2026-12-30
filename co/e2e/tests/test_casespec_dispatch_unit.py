"""发货单生单与修改指定销售单位（dispatch_unit）的登记、SQL 形状与件数计算测试。不连接服务器。"""

from __future__ import annotations

import unittest
from decimal import Decimal
from pathlib import Path

from co.e2e import shard_assign
from co.e2e.casespec import catalog, ops_run
from co.e2e.casespec.dispatch_unit import _DELETE, _State, _one_disp_row, _reconcile
from co.e2e.casespec.dispatch_unit_sql import (
    disp_lines_sql,
    disp_stamp_sql,
    dispatch_unit_samples,
    expected_pieces,
    inv_lines_sql,
    out_lines_sql,
    pick_sql,
    same_dec,
    so_lines_sql,
)
from co.e2e.casespec.stock_plus import _Fail

_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


class DispatchUnitSpecTest(unittest.TestCase):
    def test_case_and_op_registered(self) -> None:
        self.assertIn("dispatch-gen-unit", catalog.known_names())
        self.assertTrue(ops_run.has_op("dispatch_unit"))

    def test_sql_shapes_and_samples(self) -> None:
        samples = dispatch_unit_samples()
        self.assertEqual(
            [name for name, _ in samples],
            ["du-pick", "du-so-lines", "du-disp-lines", "du-disp-stamp", "du-inv-lines", "du-out-lines"],
        )
        pick = pick_sql()
        self.assertIn("iGroupType, 0) IN (1)", pick)
        self.assertNotIn("CONVERT(decimal(18,6), ISNULL(alt.iChangRate", pick)
        so = so_lines_sql("42")
        self.assertIn("FROM dbo.SO_SODetails", so)
        self.assertIn("iFHQuantity", so)
        self.assertIn("iFHNum", so)
        self.assertIn("FROM dbo.DispatchLists", disp_lines_sql("42"))
        self.assertIn("FROM dbo.DispatchList", disp_stamp_sql("42"))
        self.assertIn("FROM dbo.SaleBillVouchs", inv_lines_sql("42"))
        self.assertIn("FROM dbo.rdrecords32", out_lines_sql("42"))
        with self.assertRaises(ValueError):
            disp_lines_sql("1; DROP TABLE x")

    def test_pieces_rounding(self) -> None:
        self.assertEqual(expected_pieces(Decimal("2"), Decimal("20")), Decimal("0.100000"))
        self.assertEqual(expected_pieces(Decimal("10"), Decimal("3")), Decimal("3.333333"))
        # 保留档案换算率完整精度后再除，避免先截断 6 位引入尾差
        self.assertEqual(expected_pieces(Decimal("2"), Decimal("0.33333333")), Decimal("6.000000"))
        self.assertTrue(same_dec("0.100000", Decimal("0.1")))
        self.assertFalse(same_dec("0.100001", Decimal("0.1")))
        self.assertFalse(same_dec("0.2", Decimal("0.1")))

    def test_reconcile_tracks_pending_cleanup_and_retries_failed_delete(self) -> None:
        class _DummyRun:
            def __init__(self, pending: list[tuple[str, dict, str]]) -> None:
                self.undo = list(pending)
                self.dropped: list[tuple[str, int]] = []

            def cells(self, _sql: str) -> list[str]:
                return ["501|9001", "502|9002", "502|9003", "bad"]

            def drop(self, kind: str, doc: int) -> None:
                self.dropped.append((kind, doc))
                self.undo.append((_DELETE, {"type": kind, "id": doc}, "删除" + kind))

        # 501 仍在待删清理栈中不重复登记；502 不在栈中（含 settle 弹出后删除失败的场景）会补登重试。
        run = _DummyRun([(_DELETE, {"type": "dispatch", "id": 501}, "删除dispatch")])
        state = _State(so=10, so_lines=["1", "2"], dl=501)
        note = _reconcile(run, state)  # type: ignore[arg-type]
        self.assertEqual(run.dropped, [("dispatch", 502)])
        self.assertIn("502", note)

        # 模拟 settle 弹出 501 删除动作但删除失败：501 离开 undo 后对账会重新补登 501。
        run_popped = _DummyRun([])
        note2 = _reconcile(run_popped, state)  # type: ignore[arg-type]
        self.assertEqual(run_popped.dropped, [("dispatch", 501), ("dispatch", 502)])
        self.assertIn("501", note2)

    def test_one_disp_row_rejects_empty_or_multiple(self) -> None:
        class _RowsRun:
            def __init__(self, rows: list[str]) -> None:
                self._rows = rows

            def cells(self, _sql: str) -> list[str]:
                return list(self._rows)

        with self.assertRaises(_Fail):
            _one_disp_row(_RowsRun([]), 501, "空回读")  # type: ignore[arg-type]
        with self.assertRaises(_Fail):
            _one_disp_row(_RowsRun(["a", "b"]), 501, "多行回读")  # type: ignore[arg-type]
        self.assertEqual(_one_disp_row(_RowsRun(["only"]), 501, "单行"), "only")

    @unittest.skipUnless(_SHARDS.is_file(), "没有私有 shards.json")
    def test_shard_registered(self) -> None:
        table = shard_assign.load(_SHARDS)
        owners = [lane for lane, names in table.lanes.items() if "dispatch-gen-unit" in names]
        self.assertEqual(len(owners), 1)
        self.assertIn(owners[0], ("ref", "prod1", "prod2", "prod4"))
        self.assertIn("prod2", table.limits.get("dispatch-gen-unit", ()))


if __name__ == "__main__":
    unittest.main()
