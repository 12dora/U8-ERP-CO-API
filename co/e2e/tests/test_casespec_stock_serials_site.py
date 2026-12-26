"""序列号用例共用部分（stock_serials_site）：略过的步骤写进说明，账套选项在任何情况下写回。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec import stock_serials_site as site_mod
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable


class _FakeRun:
    """只认本用例的读写 SQL：state 是选项和仓库标志的当前值，broken 里的写入返回 0 行。"""

    def __init__(self, option: str = "FALSE") -> None:
        self.state = {"option": option, "W01": "0", "W02": "1"}
        self.broken: set[str] = set()
        self.clean_error: Exception | None = None

    def cell(self, query: str) -> str:
        if query == q.sn_option_sql():
            return self.state["option"]
        for wh in ("W01", "W02"):
            if query == q.wh_flag_sql(wh):
                return self.state[wh]
            for flag in "01":
                if query == q.set_wh_flag_sql(wh, flag):
                    return self._write(wh, flag)
        value = query.split("cValue = N'")[1].split("'")[0]
        return self._write("option", value)

    def _write(self, key: str, value: str) -> str:
        if key in self.broken:
            return "0"
        self.state[key] = value
        return "1"

    def cleanup(self) -> str:
        if self.clean_error is not None:
            raise self.clean_error
        return ""


class RestoreTests(unittest.TestCase):
    before = {"option": "FALSE", "W01": "0", "W02": "1"}

    def test_uppercase_value_restored(self) -> None:
        run = _FakeRun()

        def body() -> tuple[str, str]:
            self.assertEqual(run.state, {"option": "True", "W01": "1", "W02": "1"})
            return "PASS", "ok"

        self.assertEqual(site_mod._with_serials(run, ["W01", "W02"], body), ("PASS", "ok"))  # type: ignore[arg-type]
        self.assertEqual(run.state, self.before)

    def test_restored_after_unexpected_error(self) -> None:
        run = _FakeRun()
        run.clean_error = OSError("连接断开")

        def body() -> tuple[str, str]:
            raise TypeError("意外")

        with self.assertRaises(TypeError):
            site_mod._with_serials(run, ["W01", "W02"], body)  # type: ignore[arg-type]
        self.assertEqual(run.state, self.before)

    def test_cleanup_error_reported(self) -> None:
        run = _FakeRun()
        run.clean_error = RuntimeError("连接断开")
        with self.assertRaisesRegex(_Fail, "清理失败：连接断开"):
            site_mod._with_serials(run, ["W01"], lambda: ("PASS", ""))  # type: ignore[arg-type]
        self.assertEqual(run.state, self.before)

    def test_unknown_value_changes_nothing(self) -> None:
        run = _FakeRun("maybe")
        with self.assertRaises(ValueError):
            site_mod._with_serials(run, ["W01"], lambda: ("PASS", ""))  # type: ignore[arg-type]
        self.assertEqual(run.state, {**self.before, "option": "maybe"})

    def test_one_failed_write_does_not_stop_the_rest(self) -> None:
        run = _FakeRun()

        def body() -> tuple[str, str]:
            run.broken = {"W01"}
            return "PASS", ""

        with self.assertRaisesRegex(_Fail, "仓库 W01 的序列号管理没能写回原值"):
            site_mod._with_serials(run, ["W01", "W02"], body)  # type: ignore[arg-type]
        self.assertEqual(run.state["option"], "FALSE")


class _StepRun:
    def __init__(self) -> None:
        self.undo: list[int] = []

    def settle(self, count: int) -> None:
        del self.undo[len(self.undo) - count:]


class _StepSite:
    def __init__(self) -> None:
        self.run = _StepRun()
        self.wh = "W01"
        self.stock: list[str] = []

    def fresh(self, count: int) -> list[str]:
        return ["SN"] * count

    def stock_rows(self) -> list[tuple[list[str], dict]]:
        return [(self.stock, {})]

    def states(self, *_args: object) -> None:
        pass


class StepTests(unittest.TestCase):
    def setUp(self) -> None:
        self.real = site_mod.stock_in
        site_mod.stock_in = lambda site, _wh, _rows: site.run.undo.append(0) or 0  # type: ignore[assignment,func-returns-value]

    def tearDown(self) -> None:
        site_mod.stock_in = self.real

    def test_skipped_steps_named(self) -> None:
        site = _StepSite()

        def skip(at: _StepSite) -> None:
            at.run.undo.append(1)
            raise _NotApplicable("账套没有工作日历")

        steps = (("甲", lambda _site: None), ("乙", skip))
        status, note = site_mod.run_steps(site, steps)  # type: ignore[arg-type]
        self.assertEqual((status, note), ("PASS", "略过 1 步：乙（账套没有工作日历）；已做 1 步：甲"))
        self.assertEqual(site.run.undo, [])
        self.assertIn("略过 0 步；", site_mod.run_steps(site, steps[:1])[1])  # type: ignore[arg-type]


if __name__ == "__main__":
    unittest.main()
