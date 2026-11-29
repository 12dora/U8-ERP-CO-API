"""期间损益结转、自定义转账用例（gl_transfer）的登记、分片、SQL 形状和离线回放。不连接服务器。

期间损益由 U8 组件按收入、支出各生成一张：核对模式只核对「已结平为零 / 至多各一张且列出已有凭证」，
生成一轮核对 pack、标记、线索号、再生成 409。"""

from __future__ import annotations

import re
import unittest
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec import gl_transfer as gt
from co.e2e.casespec import gl_transfer_sql as q
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.gl_voucher_sql import gl_key
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("gl-transfer-pnl-parity", "gl-transfer-custom-parity", "gl-transfer-pnl-regen", "gl-transfer-pnl-complement", "gl-transfer-test-only")
_U8 = ["6001|||||P1|800.00|0.00", "4103||||||0.00|800.00"]


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _FakeRun:
    """假 _Run：SQL 按查询里的关键字回答，桥按路由回答。"""

    def __init__(self, reply: tuple[int, dict], oracle: str = "2|0|") -> None:
        self.env = SimpleNamespace(today="2026-09-28")
        self.spec = CaseSpec("gl-transfer-pnl-parity", "t")
        self.reply = reply
        self.oracle = oracle
        self.sent: list[tuple[str, dict]] = []

    def send(self, route: str, extra: dict) -> tuple[int, dict]:
        self.sent.append((route, dict(extra)))
        return self.reply

    def cells(self, query: str) -> list[str]:
        if "ORDER BY v.inid" in query:
            return list(_U8)
        if "GROUP BY v.csign, v.ino_id" in query:
            return ["转|355|期间损益结转|2|1|1|张三"]
        if "FULL OUTER JOIN" in query:
            return [self.oracle]
        return ["2025|6|1"]

    def cell(self, query: str) -> str:
        cells = self.cells(query)
        return cells[0] if cells else ""

    def pick(self, query: str, count: int) -> list[str] | None:
        parts = self.cell(query).split("|")
        return parts if len(parts) == count else None


class _CustomRun(_FakeRun):
    """自定义转账：第 12 期有一张按年取数定义的凭证（结转本年利润）和一张按月的（结转制造费用）。"""

    def __init__(self, reply: tuple[int, dict], yearly: list[str], month: bool = True) -> None:
        super().__init__(reply)
        self.yearly = yearly
        self.month = month

    def cells(self, query: str) -> list[str]:
        if "ROW:' + COALESCE" in query:
            return list(self.yearly)
        if "NOT IN (" in query:
            return ["2025|12|1"] if self.month else []
        if "GROUP BY v.csign, v.ino_id" in query:
            return ["转|10|结转本年利润|2|1|1|张三", "转|11|结转制造费用|2|1|1|张三"]
        return super().cells(query)


def _dry(lines: list[dict], excluded: list[dict] | None = None, packs: tuple[str, ...] = ("income",)) -> tuple[int, dict]:
    vouchers = [{"sign": "转", "digest": "期间损益结转", "pack": pack, "lines": lines} for pack in packs]
    listed = excluded if excluded is not None else [{"sign": "转", "no": 355}]
    transfer = {"kind": "pnl", "vouchers": vouchers, "excluded": listed}
    return 200, {"ok": True, "dry_run": True, "mode": "validate", "detail": {"transfer": transfer}}


_ZERO = (409, {"code": "state_mismatch", "message": "没有需要结转的金额"})


class _CycleRun(_FakeRun):
    """生成一轮：第 9 期可结转；预演、生成、再生成按顺序回答，回读标记全对。"""

    def __init__(
        self, preview: tuple[int, dict], marks: str = "2|2|2|2|2|1|2|2", existing: str = "0", packs: tuple[str, ...] = ("income",)
    ) -> None:
        super().__init__(preview)
        self.marks = marks
        self.existing = existing
        self.undo: list[tuple[str, dict, str]] = []
        vouchers = [
            {"sign": "转", "period": 9, "no": 31 + i, "lines": 2, "pack": pack, "out_no": _out_no(31 + i)} for i, pack in enumerate(packs)
        ]
        made = {"ok": True, "count": len(packs), "vouchers": vouchers}
        again = (409, {"code": "state_mismatch", "message": "本期还有未记账的凭证（转-31 等），请先记账：结转只取已记账的余额"})
        self.replies = [preview, (200, made), again]
        self.probe: tuple[int, dict] = (200, {"ok": True, "dry_run": True})

    def send(self, route: str, extra: dict) -> tuple[int, dict]:
        self.sent.append((route, dict(extra)))
        if route in (gt.VOID, gt.DELETE):
            return 200, {"ok": True}
        if extra.get("exclude_existing"):  # 删除前探第二级写入
            return self.probe
        return self.replies.pop(0)

    def ok(self, route: str, extra: dict, what: str) -> dict:
        status, payload = self.send(route, extra)
        if status != 200:
            raise gt._Fail(what)
        return payload

    def cells(self, query: str) -> list[str]:
        if "dbo.GL_mend AS m" in query:
            return ["9|" + self.existing]
        if "COUNT(DISTINCT v.coutno_id)" in query:
            found = re.search(r"v\.ino_id = (\d+)", query)
            return [self.marks + "|" + _out_no(int(found.group(1)) if found else 0)]
        return super().cells(query)


def _out_no(no: int) -> str:
    """回读的 coutno_id：GL + 13 位（实测如 GL0000000002672），按凭证号区分。"""
    return f"GL{2641 + no:013d}"


_GOOD = [
    {"account": "6001", "item": "P1", "debit": 800, "credit": 0},
    {"account": "4103", "debit": 0, "credit": 800.0},
]


_ROWS = ["转|31|期间损益结转|2|1|1|张三", "转|33|期间损益结转|2|0|0|张三"]
_SECOND = (
    200,
    {
        "ok": True,
        "count": 1,
        "vouchers": [{"sign": "转", "period": 9, "no": 33, "lines": 2, "pack": "expense", "out_no": _out_no(33)}],
        "existing": [{"sign": "转", "no": 31, "pack": "income"}],
    },
)


class _ComplementRun(_CycleRun):
    """补生成：预演、生成（收入 31、支出 32）、补生成（支出 33）按顺序回答；其他路由 200，可指定拒绝。"""

    def __init__(
        self, second: tuple[int, dict], refuse: dict | None = None, packs: tuple[str, ...] = ("income", "expense"), existing: str = "0"
    ) -> None:
        super().__init__(_dry(_GOOD, packs=packs), packs=packs, existing=existing)
        self.replies = self.replies[:2] + [second]
        self.refuse = refuse or {}
        self.rows: list[str] = []

    def send(self, route: str, extra: dict) -> tuple[int, dict]:
        self.sent.append((route, dict(extra)))
        if route == gt.UNPOST:
            self.rows = []
        if route != gt.PNL:
            return self.refuse.get(route, (200, {"ok": True}))
        if extra.get("exclude_existing"):
            return self.probe
        reply = self.replies.pop(0)
        if not self.replies and reply[0] == 200:
            self.rows = list(_ROWS)
        return reply

    def settle(self, count: int) -> None:
        """同真 _Run.settle：立刻执行最近记下的 count 个清理动作。"""
        for _ in range(count):
            route, extra, what = self.undo.pop()
            self.ok(route, extra, what)

    def cells(self, query: str) -> list[str]:
        if "GROUP BY v.csign, v.ino_id" in query:
            return list(self.rows)
        return super().cells(query)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_ops(self) -> None:
        names = known_names()
        for name in _NAMES:
            self.assertEqual(names.count(name), 1, name)
        for spec in gt.gl_transfer_cases():
            self.assertTrue(spec.requires_login and spec.optional and spec.routes and "gl" in spec.tags)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_changed_files_select_the_cases(self) -> None:
        catalog = list(known_names())
        for path in ("co/bridge/src/GlTransfer.cs", "co/bridge/src/GlTransferPnl.cs", "api/u8co_api/co_models_gl_transfer.py"):
            picked = select_changed([path], catalog)
            for name in _NAMES:
                self.assertIn(name, picked, path)


class SqlTests(unittest.TestCase):
    def test_samples_pass_the_guard(self) -> None:
        for name, query in q.gl_transfer_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn("N'ROW:'", query)

    def test_values_are_whitelisted(self) -> None:
        query = q.lines_sql("2025", gl_key(6, "转", 355))
        self.assertIn("v.iyear = 2025 AND v.iperiod = 6 AND v.csign = N'转' AND v.ino_id = 355", query)
        with self.assertRaises(ValueError):
            q.month_sql("2026; --", q.PNL_SIGN)
        with self.assertRaises(ValueError):
            q.vouchers_sql("2025", "13", q.PNL_SIGN)
        with self.assertRaises(ValueError):
            q.vouchers_sql("2025", "6", "x' OR 1=1")
        with self.assertRaises(ValueError):
            q.safe_digest("结转'; DROP")
        self.assertNotIn("NOT IN", q.month_sql("2026", q.CUSTOM_SIGN))
        self.assertIn("t.cformula LIKE N'%年%'", q.month_sql("2026", q.CUSTOM_SIGN, skip_year=True))
        self.assertEqual(q.safe_digest("结转示例费用分摊"), "结转示例费用分摊")

    def test_cycle_and_marks_sql(self) -> None:
        query = q.cycle_month_sql("2026", "9")
        self.assertIn("m.iperiod BETWEEN 1 AND 9", query)
        self.assertIn("ISNULL(m.bflag, 0) = 0", query)
        with self.assertRaises(ValueError):
            q.cycle_month_sql("2026", "13")
        marks = q.marks_sql("2025", gl_key(6, "转", 355))
        self.assertIn("v.cpzchcode", marks)
        self.assertIn("LIKE N'GL" + "[0-9]" * 13 + "'", marks)
        self.assertIn("ISNULL(MAX(v.coutno_id), N'')", marks)

    def test_last_day(self) -> None:
        self.assertEqual(gt.last_day(2025, 6), "2025-06-30")
        self.assertEqual(gt.last_day(2024, 2), "2024-02-29")


class ReplayTests(unittest.TestCase):
    def test_pnl_parity_zero_passes_and_sends_exclude(self) -> None:
        run = _FakeRun(_ZERO)
        status, detail = gt.pnl_parity_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        self.assertIn("结平", detail)
        route, body = run.sent[-1]
        self.assertEqual(route, gt.PNL)
        self.assertEqual(body, {"fiscal_year": 2025, "period": 6, "dry_run": True, "exclude_existing": True, "date": "2025-06-30"})

    def test_pnl_parity_vouchers_list_existing(self) -> None:
        for packs in (("income",), ("expense",), ("income", "expense")):
            status, detail = gt.pnl_parity_body(_FakeRun(_dry(_GOOD, packs=packs)))  # type: ignore[arg-type]
            self.assertEqual(status, "PASS", detail)
            self.assertIn("excluded", detail)

    def test_pnl_parity_bad_preview_fails(self) -> None:
        bad = [dict(_GOOD[0], debit=799.99), _GOOD[1]]
        closed = (409, {"code": "state_mismatch", "message": "该期间总账已结账"})
        twice = _dry(_GOOD, packs=("income", "income"))
        swapped = _dry(_GOOD, packs=("expense", "income"))
        for reply in (_dry(bad), _dry(_GOOD, excluded=[]), twice, swapped, _dry(_GOOD, packs=()), closed):
            with self.assertRaises(gt._Fail):
                gt.pnl_parity_body(_FakeRun(reply))  # type: ignore[arg-type]

    def test_pnl_cycle_passes_and_registers_cleanup(self) -> None:
        run = _CycleRun(_dry(_GOOD))
        status, detail = gt.regen_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        dry, made, again = run.sent
        self.assertEqual(dry[1], {"fiscal_year": 2026, "period": 9, "dry_run": True})
        self.assertNotIn("dry_run", made[1])
        self.assertEqual(made, again)
        self.assertEqual([item[0] for item in run.undo], [gt.DELETE, gt.VOID])
        self.assertEqual(run.undo[0][1], {"period": 9, "sign": "转", "no": 31})

    def test_pnl_cycle_two_packs(self) -> None:
        packs = ("income", "expense")
        run = _CycleRun(_dry(_GOOD, packs=packs), packs=packs)
        status, detail = gt.regen_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        self.assertIn("2 张", detail)
        self.assertEqual(len(run.undo), 4)
        with self.assertRaises(gt._Fail):
            gt.regen_body(_CycleRun(_dry(_GOOD, packs=packs)))  # type: ignore[arg-type]

    def test_pnl_cycle_drops_existing_u8_vouchers_first(self) -> None:
        run = _CycleRun(_dry(_GOOD), existing="1")
        status, detail = gt.regen_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([route for route, _ in run.sent[:3]], [gt.PNL, gt.VOID, gt.DELETE])
        self.assertEqual(run.sent[0][1], {"fiscal_year": 2026, "period": 9, "dry_run": True, "exclude_existing": True})
        self.assertIn("作废删除 U8", detail)
        self.assertIn("与原凭证一致", detail)

    def test_pnl_cycle_compares_with_deleted_u8_vouchers(self) -> None:
        """原 U8 凭证的分录在删除前读出；重新生成的与它不同 FAIL（预演与保存一致也不行）。"""
        run = _CycleRun(_dry(_GOOD), existing="1")
        lines = run.cells
        deleted: list[bool] = []

        def cells(query: str) -> list[str]:
            if "ORDER BY v.inid" in query and not deleted:
                deleted.append(True)
                return ["6001|||||P1|700.00|0.00", "4103||||||0.00|700.00"]
            return lines(query)

        run.cells = cells  # type: ignore[method-assign]
        with self.assertRaises(gt._Fail) as caught:
            gt.regen_body(run)  # type: ignore[arg-type]
        self.assertIn("原 U8 凭证", str(caught.exception))

    def test_pnl_cycle_out_no(self) -> None:
        """响应的 out_no 要等于保存的 coutno_id；两张的 out_no、凭证号要不同。"""
        run = _CycleRun(_dry(_GOOD))
        run.replies[1][1]["vouchers"][0]["out_no"] = "GL0000000009999"
        with self.assertRaises(gt._Fail) as caught:
            gt.regen_body(run)  # type: ignore[arg-type]
        self.assertIn("coutno_id", str(caught.exception))
        packs = ("income", "expense")
        for field, value in (("out_no", _out_no(31)), ("no", 31)):
            run = _CycleRun(_dry(_GOOD, packs=packs), packs=packs)
            run.replies[1][1]["vouchers"][1][field] = value
            with self.assertRaises(gt._Fail) as caught:
                gt.regen_body(run)  # type: ignore[arg-type]
            self.assertIn("互不相同", str(caught.exception))

    def test_pnl_cycle_failures(self) -> None:
        with self.assertRaises(gt._NotApplicable):
            gt.regen_body(_CycleRun(_ZERO))  # type: ignore[arg-type]
        run = _CycleRun(_dry(_GOOD), marks="2|2|2|2|2|1|2|1")
        with self.assertRaises(gt._Fail):
            gt.regen_body(run)  # type: ignore[arg-type]
        self.assertEqual(len(run.undo), 2)
        with self.assertRaises(gt._Fail):
            gt.regen_body(_CycleRun(_dry([dict(_GOOD[0], item=""), _GOOD[1]])))  # type: ignore[arg-type]

    def test_complement_passes_and_restores(self) -> None:
        run = _ComplementRun(_SECOND)
        status, detail = gt.complement_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        routes = [route for route, _ in run.sent]
        self.assertEqual(
            routes,
            [gt.PNL, gt.PNL, gt.VOID, gt.DELETE, gt.VERIFY, gt.POST, gt.PNL]
            + [gt.VOID, gt.DELETE, gt.UNPOST, gt.UNVERIFY, gt.VOID, gt.DELETE],
        )
        self.assertEqual(run.sent[2][1], {"period": 9, "sign": "转", "no": 32})
        self.assertEqual(run.sent[5][1], {"period": 9, "vouchers": [{"sign": "转", "no": 31}]})
        self.assertNotIn("dry_run", run.sent[1][1])
        self.assertEqual(run.sent[1], run.sent[6])
        self.assertEqual(run.sent[7][1]["no"], 33)
        self.assertEqual(run.undo, [])
        self.assertIn("existing", detail)

    def test_complement_verify_or_post_refused_is_not_applicable(self) -> None:
        for route, left in ((gt.VERIFY, [gt.DELETE, gt.VOID]), (gt.POST, [gt.DELETE, gt.VOID, gt.UNVERIFY])):
            run = _ComplementRun(_SECOND, refuse={route: (409, {"code": "state_mismatch", "message": "序时控制"})})
            with self.assertRaises(gt._NotApplicable) as caught:
                gt.complement_body(run)  # type: ignore[arg-type]
            self.assertIn("序时控制", str(caught.exception))
            self.assertEqual([item[0] for item in run.undo], left)
        run = _ComplementRun(_SECOND, refuse={gt.VERIFY: (500, {"code": "internal"})})
        with self.assertRaises(gt._Fail):
            gt.complement_body(run)  # type: ignore[arg-type]

    def test_complement_second_call_refused_fails_with_message(self) -> None:
        again = (409, {"code": "state_mismatch", "message": "本期还有未记账的凭证"})
        run = _ComplementRun(again)
        with self.assertRaises(gt._Fail) as caught:
            gt.complement_body(run)  # type: ignore[arg-type]
        self.assertIn("409", str(caught.exception))
        self.assertIn("本期还有未记账的凭证", str(caught.exception))
        self.assertEqual([item[0] for item in run.undo], [gt.DELETE, gt.VOID, gt.UNVERIFY, gt.UNPOST])

    def test_complement_checks_response_and_db(self) -> None:
        wrong = dict(_SECOND[1], existing=[{"sign": "转", "no": 31, "pack": "expense"}])
        two = dict(_SECOND[1], count=2)
        for reply in ((200, wrong), (200, two)):
            with self.assertRaises(gt._Fail):
                gt.complement_body(_ComplementRun(reply))  # type: ignore[arg-type]
        run = _ComplementRun(_SECOND)
        base_cells = run.cells

        def cells(query: str) -> list[str]:
            return ["转|31|x|2|0|0|张三", _ROWS[1]] if "GROUP BY v.csign" in query else base_cells(query)

        run.cells = cells  # type: ignore[method-assign]
        with self.assertRaises(gt._Fail) as caught:
            gt.complement_body(run)  # type: ignore[arg-type]
        self.assertIn("两张期间损益凭证", str(caught.exception))

    def test_tier2_refused_before_dropping_existing(self) -> None:
        """已有期间损益凭证时先探第二级写入：403 记 N/A，不能先发过作废、删除。"""
        refused = (403, {"code": gt.TEST_ONLY, "message": "只对测试账套开放"})
        runs = (_ComplementRun(_SECOND, existing="1"), _CycleRun(_dry(_GOOD), existing="1"))
        for run, body in zip(runs, (gt.complement_body, gt.regen_body), strict=True):
            run.probe = refused
            with self.assertRaises(gt._NotApplicable) as caught:
                body(run)  # type: ignore[arg-type]
            self.assertIn("403", str(caught.exception))
            self.assertEqual([route for route, _ in run.sent], [gt.PNL])
            self.assertEqual(run.undo, [])

    def test_complement_not_applicable_cases(self) -> None:
        with self.assertRaises(gt._NotApplicable) as caught:
            gt.complement_body(_ComplementRun(_SECOND, packs=("income",)))  # type: ignore[arg-type]
        self.assertIn("两张", str(caught.exception))
        with self.assertRaises(gt._NotApplicable):
            gt.complement_body(_CycleRun(_ZERO))  # type: ignore[arg-type]
        refused = (403, {"code": gt.TEST_ONLY, "message": "只对测试账套开放"})
        with self.assertRaises(gt._NotApplicable):
            gt.complement_body(_CycleRun(refused))  # type: ignore[arg-type]

    def test_complement_leftover_after_restore_fails(self) -> None:
        run = _ComplementRun(_SECOND)
        base_send = run.send

        def send(route: str, extra: dict) -> tuple[int, dict]:
            reply = base_send(route, extra)
            if route == gt.DELETE:
                run.rows = list(_ROWS)  # 删除之后仍查得到凭证
            return reply

        run.send = send  # type: ignore[method-assign]
        with self.assertRaises(gt._Fail) as caught:
            gt.complement_body(run)  # type: ignore[arg-type]
        self.assertIn("还原后", str(caught.exception))

    def test_test_only_bridge_falls_back_to_sql(self) -> None:
        refused = (403, {"code": gt.TEST_ONLY, "message": "期间损益结转只对配置为测试账套的账套开放"})
        with self.assertRaises(gt._NotApplicable):
            gt.pnl_parity_body(_FakeRun(refused))  # type: ignore[arg-type]
        with self.assertRaises(gt._Fail):
            gt.pnl_parity_body(_FakeRun(refused, oracle="2|1|6001|||||P1|800.00|700.00"))  # type: ignore[arg-type]
        with self.assertRaises(gt._NotApplicable):
            gt.pnl_parity_body(_FakeRun((403, {"code": "feature_disabled"})))  # type: ignore[arg-type]

    def test_custom_parity_skips_year_definitions(self) -> None:
        reply = 200, {"dry_run": True, "detail": {"transfer": {"vouchers": [{"digest": "结转制造费用", "lines": _GOOD}]}}}
        run = _CustomRun(reply, ["结转本年利润"])
        status, detail = gt.custom_parity_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        self.assertIn("按年取数", detail)
        self.assertEqual(run.sent[-1][1]["period"], 12)
        with self.assertRaises(gt._Fail):
            gt.custom_parity_body(_CustomRun(reply, []))  # type: ignore[arg-type]

    def test_custom_parity_only_year_definitions_is_na(self) -> None:
        reply = 200, {"dry_run": True, "detail": {"transfer": {"vouchers": []}}}
        with self.assertRaises(gt._NotApplicable) as caught:
            gt.custom_parity_body(_CustomRun(reply, ["结转本年利润"], month=False))  # type: ignore[arg-type]
        self.assertIn("按年取数", str(caught.exception))
        with self.assertRaises(gt._NotApplicable):
            gt.custom_parity_body(_CustomRun(reply, ["结转本年利润", "结转制造费用"]))  # type: ignore[arg-type]

    def test_test_only_case(self) -> None:
        refused = (403, {"code": gt.TEST_ONLY})
        self.assertEqual(gt.test_only_body(_FakeRun(refused))[0], "PASS")  # type: ignore[arg-type]
        disabled = (403, {"code": "feature_disabled"})
        self.assertEqual(gt.test_only_body(_FakeRun(disabled))[0], "PASS")  # type: ignore[arg-type]
        with self.assertRaises(gt._NotApplicable):
            gt.test_only_body(_FakeRun((409, {"code": "state_mismatch"})))  # type: ignore[arg-type]


if __name__ == "__main__":
    unittest.main()
