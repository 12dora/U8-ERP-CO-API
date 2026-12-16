"""期间损益结转本年利润带辅助核算用例（gl_transfer_pnl_aux）的登记、分片、SQL 守卫与离线回放。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace

from co.e2e.casespec import gl_transfer as gt
from co.e2e.casespec import gl_transfer_pnl_aux as aux
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"
_OUT1 = "GL0000000004281"
_OUT2 = "GL0000000004282"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _dry_reply() -> tuple[int, dict]:
    vouchers = [
        {
            "sign": "转",
            "digest": "期间损益结转",
            "pack": "expense",
            "lines": [
                {"account": "803", "dept": "D1", "debit": 11.0, "credit": 0.0},
                {"account": "803", "dept": "D2", "debit": 22.0, "credit": 0.0},
                {"account": "801", "dept": "D1", "debit": 0.0, "credit": 11.0},
                {"account": "801", "dept": "D2", "debit": 0.0, "credit": 22.0},
            ],
        },
        {
            "sign": "转",
            "digest": "期间损益结转",
            "pack": "expense",
            "lines": [
                {"account": "4103", "debit": 33.0, "credit": 0.0},
                {"account": "802", "debit": 0.0, "credit": 33.0},
            ],
        },
    ]
    return 200, {"ok": True, "dry_run": True, "mode": "validate", "detail": {"transfer": {"kind": "pnl", "vouchers": vouchers}}}


def _real_reply() -> tuple[int, dict]:
    return 200, {
        "ok": True,
        "count": 2,
        "vouchers": [
            {"sign": "转", "period": 10, "no": 1, "lines": 4, "pack": "expense", "out_no": _OUT1},
            {"sign": "转", "period": 10, "no": 2, "lines": 2, "pack": "expense", "out_no": _OUT2},
        ],
    }


_SAVED_1 = ["803|D1|||||11.00|0.00", "803|D2|||||22.00|0.00", "801|D1|||||0.00|11.00", "801|D2|||||0.00|22.00"]
_SAVED_2 = ["4103||||||33.00|0.00", "802||||||0.00|33.00"]
_REFUSE = (
    409,
    {"code": "state_mismatch", "message": "U8 生成的分录缺少必填辅助核算（科目 803：部门；缺少该维度的损益科目：802），请在 U8 客户端结转"},
)


_STATIC_SQL = (
    ("FROM dbo.GL_mend", ["9|10"]),
    ("c.cclass = N'权益'", ["803"]),
    ("c.cclass = N'资产'", ["1131"]),
    ("c.bdept), 0) = 1", ["53|转|801|4103"]),
    ("FROM dbo.GL_bautotran AS t1", ["143|转|802|4103"]),
)


class _AuxRun:
    def __init__(
        self,
        *,
        pnl_replies: list[tuple[int, dict]] | None = None,
        probe_reply: tuple[int, dict] | None = None,
        dept_rows: list[str] | None = None,
        saved1: list[str] | None = None,
    ) -> None:
        self.env = SimpleNamespace(today="2026-10-15")
        self.spec = CaseSpec("gl-transfer-pnl-aux", "t")
        self.undo: list[tuple[str, dict, str]] = []
        self.sqls: list[str] = []
        self.probe_reply = probe_reply or (200, {"ok": True, "dry_run": True})
        self.pnl_replies = list(pnl_replies) if pnl_replies is not None else [_dry_reply(), _real_reply(), _REFUSE, _REFUSE]
        self.dept_rows = dept_rows if dept_rows is not None else ["D1|0.00", "D2|0.00"]
        self.saved1 = saved1 if saved1 is not None else list(_SAVED_1)
        self.leftover: list[str] = []
        self.fail_update_substr = ""

    def send(self, route: str, extra: dict) -> tuple[int, dict]:
        if route == gt.PNL and extra.get("exclude_existing"):
            return self.probe_reply
        if route == gt.PNL:
            return self.pnl_replies.pop(0)
        if route == aux._CREATE:
            return 200, {"ok": True, "period": 9, "sign": "转", "no": 197}
        return 200, {"ok": True}

    def ok(self, route: str, extra: dict, what: str) -> dict:
        status, payload = self.send(route, extra)
        if status != 200:
            raise gt._Fail(what)
        return payload

    def settle(self, count: int) -> None:
        for _ in range(count):
            route, extra, what = self.undo.pop()
            self.ok(route, extra, what)

    def cells(self, query: str) -> list[str]:
        self.sqls.append(query)
        if self.fail_update_substr and self.fail_update_substr in query:
            raise RuntimeError("boom on restore")
        for needle, rows in _STATIC_SQL:
            if needle in query:
                return list(rows)
        return self._dynamic_cells(query)

    def _dynamic_cells(self, query: str) -> list[str]:
        if "FROM dbo.Department" in query:
            return list(self.dept_rows)
        if "COUNT(DISTINCT v.coutno_id)" in query:
            return ["4|4|4|4|4|1|4|4|" + _OUT1] if "ino_id = 1" in query else ["2|2|2|2|2|1|2|2|" + _OUT2]
        if "ORDER BY v.inid" in query:
            return list(self.saved1) if "ino_id = 1" in query else list(_SAVED_2)
        if "GROUP BY v.csign, v.ino_id" in query:
            return list(self.leftover)
        return ["1"]

    def cell(self, query: str) -> str:
        rows = self.cells(query)
        return rows[0] if rows else ""

    def pick(self, query: str, count: int) -> list[str] | None:
        parts = self.cell(query).split("|")
        return parts if len(parts) == count else None


class RegistryAndSqlTests(unittest.TestCase):
    def test_registered_in_catalog_ops_shards_and_coverage(self) -> None:
        name = "gl-transfer-pnl-aux"
        self.assertEqual(known_names().count(name), 1)
        self.assertTrue(ops_run.has_op("gl_transfer_pnl_aux"))
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        self.assertIn(name, shards["lanes"]["ref"])
        for path in ("co/bridge/src/GlTransferPnl.cs", "co/bridge/src/GlPnlCheck.cs", "co/bridge/src/GlFxSave.cs"):
            self.assertIn(name, select_changed([path], list(known_names())), path)

    def test_sql_samples_and_whitelists(self) -> None:
        for label, query in aux.pnl_aux_samples():
            self.assertEqual(sql_block_reason(query), "", label)
            self.assertIn("N'ROW:", query, label)
        self.assertIn("GL_bautotran AS t WHERE t.itype = 30 AND t.ccode = c.ccode", aux.pick_aux_profit_sql("2026"))
        with self.assertRaises(ValueError):
            aux.open_periods_sql("2026; DROP", "10")
        with self.assertRaises(ValueError):
            aux.open_periods_sql("2026", "13")
        with self.assertRaises(ValueError):
            aux.set_code_dept_sql("2026", "803; --", True)
        with self.assertRaises(ValueError):
            aux.set_tran_profit_sql("1' OR '1'='1", "803")


class ReplayTests(unittest.TestCase):
    def test_happy_path_and_cleanup(self) -> None:
        run = _AuxRun()
        status, detail = aux.pnl_aux_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        self.assertIn("803(bdept=1)", detail)
        updates = [s for s in run.sqls if "UPDATE dbo." in s]
        self.assertEqual(len(updates), 6)
        self.assertIn("SET bdept = 0", updates[-1])
        self.assertIn("SET ccode = N'4103'", updates[-2])
        self.assertIn("SET ccode = N'4103'", updates[-3])

    def test_existing_dept_balance_is_accounted_for(self) -> None:
        _, dry = _dry_reply()
        dry["detail"]["transfer"]["vouchers"][0]["lines"][0]["debit"] = 61.0
        dry["detail"]["transfer"]["vouchers"][0]["lines"][2]["credit"] = 61.0
        saved1 = ["803|D1|||||61.00|0.00", "803|D2|||||22.00|0.00", "801|D1|||||0.00|61.00", "801|D2|||||0.00|22.00"]
        run = _AuxRun(pnl_replies=[(200, dry), _real_reply(), _REFUSE, _REFUSE], dept_rows=["D1|50.00", "D2|0.00"], saved1=saved1)
        status, _ = aux.pnl_aux_body(run)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS")

    def test_positive_dry_missing_aux_is_fail_not_na(self) -> None:
        run = _AuxRun(pnl_replies=[_REFUSE])
        with self.assertRaises(gt._Fail) as caught:
            aux.pnl_aux_body(run)  # type: ignore[arg-type]
        self.assertIn("缺少必填辅助核算", str(caught.exception))

    def test_positive_dry_other_409_stays_na(self) -> None:
        other = (409, {"code": "state_mismatch", "message": "制单序时控制"})
        run = _AuxRun(pnl_replies=[other])
        with self.assertRaises(gt._NotApplicable):
            aux.pnl_aux_body(run)  # type: ignore[arg-type]

    def test_tier2_refused_is_na_without_sql(self) -> None:
        run = _AuxRun(probe_reply=(403, {"code": gt.TEST_ONLY, "message": "test account only"}))
        with self.assertRaises(gt._NotApplicable):
            aux.pnl_aux_body(run)  # type: ignore[arg-type]
        self.assertEqual(run.sqls, [])

    def test_negative_saved_voucher_registered_for_cleanup(self) -> None:
        bad_real = (200, {"ok": True, "vouchers": [{"sign": "转", "period": 10, "no": 9}]})
        run = _AuxRun(pnl_replies=[_dry_reply(), _real_reply(), _REFUSE, bad_real])
        run.leftover = ["转|9|期间损益结转|2|0|0|张三", "转|10|期间损益结转|2|0|0|张三"]
        with self.assertRaises(gt._Fail) as caught:
            aux.pnl_aux_body(run)  # type: ignore[arg-type]
        self.assertIn("缺少必填辅助核算", str(caught.exception))
        stray = [(route, extra["no"]) for route, extra, _ in run.undo if extra.get("period") == 10]
        self.assertEqual(stray, [(gt.DELETE, 9), (gt.VOID, 9), (gt.DELETE, 10), (gt.VOID, 10)])

    def test_finally_restore_runs_each_in_own_try(self) -> None:
        # 故意触发还原 143 失败（精准命中还原语句），其余两条还原仍应执行并最终报 Fail。
        run = _AuxRun()
        run.fail_update_substr = "SET ccode = N'4103' WHERE itype = 30 AND inid = 2 AND ctran_id = N'143'"
        with self.assertRaises(gt._Fail) as caught:
            aux.pnl_aux_body(run)  # type: ignore[arg-type]
        self.assertIn("还原定义 143", str(caught.exception))
        updates = [s for s in run.sqls if "UPDATE dbo." in s]
        self.assertEqual(len(updates), 6)
        self.assertIn("SET bdept = 0", updates[-1])
        self.assertIn("ctran_id = N'53'", updates[-2])


if __name__ == "__main__":
    unittest.main()
