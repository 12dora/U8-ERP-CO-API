"""模块级部门数据权限翻转用例（perm_module_dep、perm_module_dep_sql）的离线测试。不连服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from co.e2e import perm_module_opts as pmo
from co.e2e.cases import Operator
from co.e2e.casespec import ops_run
from co.e2e.casespec import perm_module_dep as pm
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import PERM
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_module_dep_sql import (
    dept_hold_sql,
    dept_switch_set_sql,
    dept_switch_sql,
    option_set_sql,
    perm_module_dep_samples,
    pick_dept_sql,
    pick_doc_sql,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import is_exclusive
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("perm-module-dep", "x")
_STEP = Step("custom", sql_name="perm_module_dep")
_PERM_OP = Operator("801", "2024", "op-perm", "pw-perm")
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env(cache: str = "0") -> SimpleNamespace:
    steps: list[tuple[str, bool, str]] = []
    ctx = SimpleNamespace(
        needles=[],
        stop=None,
        cleanup_closed=None,
        steps=steps,
        add_step=lambda name, ok, note="": steps.append((name, ok, note)),
    )
    return SimpleNamespace(
        operator=Operator("801", "2024", "op-test", "pw"),
        year="2024",
        today="2026-12-14",
        ctx=ctx,
        client=object(),
        bag={"perm_cache_s": cache},
    )


class _FakeLane:
    """模拟账套库与桥：记录开关与选项改动，按 ST bDepartmentCheck 拦截 sale_out，按账套开关拦 department 档案。"""

    def __init__(self, switch_on: int = 0, supervisor: bool = False, held: str = "0", block_st: bool = True) -> None:
        self.switch_on = switch_on
        self.supervisor = supervisor
        self.held = held
        self.block_st = block_st
        self.block_arc = True
        self.opts: dict[tuple[str, str], str | None] = {
            ("ST", "bDepartmentCheck"): "False",
            ("SA", "bAuth_Dep"): "False",
            ("PU", "bCheckDepartAuth"): "False",
        }
        self.updates: list[str] = []

    def row(self, _env: object, _spec: object, query: str) -> list[str]:
        if "FROM AA_BusObject_base" in query:
            return ["1", str(self.switch_on)]
        if "UPDATE AA_BusObject_base" in query:
            self.switch_on = 1 if "bAuthControl = 1" in query else 0
            self.updates.append(f"switch={self.switch_on}")
            return ["1"]
        if "FROM AA_HoldAuth" in query:
            return [self.held, "0"]
        if "UPDATE AccInformation" in query:
            return self._update_opt(query)
        return self._pick_row(query)

    def _pick_row(self, query: str) -> list[str]:
        if "FROM RdRecord32" in query:
            return ["101"]
        if "FROM DispatchList" in query:
            return ["202"]
        if "FROM SaleBillVouch" in query:
            return ["303"]
        if "FROM Department" in query:
            return ["D901"]
        return []

    def _update_opt(self, query: str) -> list[str]:
        val: str | None = None if "cValue = NULL " in query else query.split("cValue = N'", 1)[1].split("'", 1)[0]
        mod = query.split("cSysID = N'", 1)[1].split("'", 1)[0]
        name = query.split("cName = N'", 1)[1].split("'", 1)[0]
        self.opts[(mod, name)] = val
        self.updates.append(f"{mod}.{name}={'NULL' if val is None else val}")
        return ["1"]

    def rows(self, _env: object, _spec: object, _query: str) -> list[list[str]]:
        return [[mod, name, "1" if val is None else "0", "" if val is None else val] for (mod, name), val in self.opts.items()]

    def send(self, _env: object, route: str, extra: dict) -> tuple[int, dict]:
        if route == pm.SNAP:
            return self._snap()
        if route == pm.ARC_GET:
            if self.switch_on == 1 and self.block_arc:
                return 403, {"code": "no_permission", "message": "没有该档案的数据权限"}
            return 200, {"ok": True, "archive": extra.get("archive"), "code": extra.get("code")}
        kind = extra.get("type")
        st_on = (self.opts[("ST", "bDepartmentCheck")] or "").lower() == "true"
        if kind == "sale_out" and self.switch_on == 1 and st_on and self.block_st:
            return 403, {"code": "no_permission", "message": "没有该单据的数据权限"}
        return 200, {"ok": True, "type": kind, "id": extra.get("id")}

    def _snap(self) -> tuple[int, dict]:
        st_on = (self.opts[("ST", "bDepartmentCheck")] or "").lower() == "true"
        sa_on = (self.opts[("SA", "bAuth_Dep")] or "").lower() == "true"
        mods = pmo.default_module_options()
        mods["ST"]["department"] = st_on
        mods["SA"]["department"] = sa_on
        fp = ("b" if st_on else "a") * 64
        return 200, {
            "ok": True,
            "supervisor": self.supervisor,
            "data_admin": [],
            "roles": ["R1"],
            "module_options": mods,
            "fingerprint": fp,
        }


class SqlTests(unittest.TestCase):
    def test_samples_pass_guard(self) -> None:
        names = [name for name, _sql in sample_sql()]
        for name, text in perm_module_dep_samples():
            self.assertIn(name, names)
            self.assertEqual(sql_block_reason(text), "", name)

    def test_rejects_bad_args(self) -> None:
        with self.assertRaises(ValueError):
            dept_switch_set_sql(2)
        with self.assertRaises(ValueError):
            option_set_sql("ST", "bNotAllowed", "True")
        with self.assertRaises(ValueError):
            option_set_sql("ZZ", "bBogus", "True")
        self.assertIn("SET cValue = NULL WHERE", option_set_sql("ST", "bDepartmentCheck", None))
        with self.assertRaises(ValueError):
            pick_doc_sql("transfer")
        self.assertIn("iAuthType = 0", dept_switch_sql())
        self.assertIn("cBusObId = N'department'", dept_hold_sql("op-001", []))
        self.assertIn("FROM Department", pick_dept_sql())


class FlowTests(unittest.TestCase):
    def _run(
        self,
        fake: _FakeLane,
        cache: str = "0",
        has_op: bool = True,
        restore_fn: object = None,
        env: SimpleNamespace | None = None,
    ) -> tuple[str, str]:
        op_fn = (lambda _e: _PERM_OP) if has_op else (lambda _e: None)
        restore = restore_fn or (lambda e, s, q, _c="": fake.row(e, s, q))
        with mock.patch.multiple(
            pm,
            perm_operator=op_fn,
            row=fake.row,
            rows=fake.rows,
            restore_row=restore,
            send=fake.send,
        ):
            return pm.PERM_MODULE_DEP_OPS["perm_module_dep"](env or _env(cache), _SPEC, _STEP)

    def test_happy_path_flips_and_restores(self) -> None:
        fake = _FakeLane(switch_on=0)
        status, detail = self._run(fake)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("部门档案 403", detail)
        self.assertEqual(fake.switch_on, 0)
        self.assertEqual(fake.opts[("ST", "bDepartmentCheck")], "False")
        self.assertEqual(fake.updates, ["switch=1", "ST.bDepartmentCheck=True", "ST.bDepartmentCheck=False", "switch=0"])

    def test_archive_leak_fails_and_restores(self) -> None:
        fake = _FakeLane(switch_on=0)
        fake.block_arc = False
        status, detail = self._run(fake)
        self.assertEqual(status, "FAIL")
        self.assertIn("archives/get department", detail)
        self.assertEqual(fake.switch_on, 0)

    def test_fail_still_restores(self) -> None:
        fake = _FakeLane(switch_on=0, block_st=False)
        status, detail = self._run(fake)
        self.assertEqual(status, "FAIL")
        self.assertIn("403", detail)
        self.assertEqual(fake.switch_on, 0)
        self.assertEqual(fake.opts[("ST", "bDepartmentCheck")], "False")

    def test_restore_continues_on_exception_and_fails_loudly(self) -> None:
        fake = _FakeLane(switch_on=0)
        fake.opts[("SA", "bAuth_Dep")] = "True"

        def flaky(e: object, s: object, q: str, _c: str = "") -> list[str]:
            if "cName = N'bAuth_Dep'" in q:
                raise RuntimeError("sql timeout")
            return fake.row(e, s, q)

        status, detail = self._run(fake, restore_fn=flaky)
        self.assertEqual(status, "FAIL")
        self.assertIn("SA.bAuth_Dep", detail)
        self.assertIn("RuntimeError", detail)
        # 其余选项和 department 账套开关仍被恢复，不会中途停住。
        self.assertEqual(fake.opts[("ST", "bDepartmentCheck")], "False")
        self.assertEqual(fake.switch_on, 0)

    def test_restore_zero_rowcount_fails_loudly(self) -> None:
        fake = _FakeLane(switch_on=0)

        def zero_opt(e: object, s: object, q: str, _c: str = "") -> list[str]:
            if "UPDATE AccInformation" in q:
                return ["0"]
            return fake.row(e, s, q)

        status, detail = self._run(fake, restore_fn=zero_opt)
        self.assertEqual(status, "FAIL")
        self.assertIn("未改到行", detail)
        self.assertEqual(fake.switch_on, 0)

    def test_null_option_restores_as_null(self) -> None:
        fake = _FakeLane(switch_on=0)
        fake.opts[("ST", "bDepartmentCheck")] = None
        status, detail = self._run(fake)
        self.assertEqual(status, "PASS", detail)
        self.assertIsNone(fake.opts[("ST", "bDepartmentCheck")])
        self.assertIn("ST.bDepartmentCheck=NULL", fake.updates)

    def test_long_restore_errors_marked_and_logged(self) -> None:
        fake = _FakeLane(switch_on=0)
        for mod, name in pm.DEP_OPTIONS:
            fake.opts[(mod, name)] = "True"
        env = _env("0")

        def fail_all(_e: object, _s: object, q: str, _c: str = "") -> list[str]:
            if "UPDATE AccInformation" in q:
                raise RuntimeError("x" * 70)
            if "UPDATE AA_BusObject_base" in q:
                return ["0"]
            return fake.row(_e, _s, q)

        status, detail = self._run(fake, restore_fn=fail_all, env=env)
        self.assertEqual(status, "FAIL")
        self.assertIn("已截断，完整记录见步骤日志", detail)
        self.assertEqual(len(env.ctx.steps), 1)
        step_name, step_ok, full_note = env.ctx.steps[0]
        self.assertEqual((step_name, step_ok), ("perm-module-dep-restore", False))
        self.assertGreater(len(full_note), 450)
        self.assertIn("恢复 department 数据权限开关未改到行", full_note)

    def test_not_ready_returns_na(self) -> None:
        self.assertEqual(self._run(_FakeLane(), cache="60")[0], "N/A")
        self.assertEqual(self._run(_FakeLane(), has_op=False)[0], "N/A")
        self.assertEqual(self._run(_FakeLane(supervisor=True))[0], "N/A")
        self.assertEqual(self._run(_FakeLane(held="1"))[0], "N/A")


class RegistryTests(unittest.TestCase):
    def test_registered_on_ref_lane(self) -> None:
        names = known_names()
        cases = pm.perm_module_dep_cases()
        self.assertEqual([c.name for c in cases], ["perm-module-dep"])
        spec = cases[0]
        self.assertEqual(names.count(spec.name), 1)
        self.assertTrue(spec.name.startswith(PERM))
        self.assertTrue(spec.requires_login and spec.optional and is_exclusive(spec))
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        self.assertIn("perm-module-dep", shards["lanes"]["ref"])
        self.assertIn("perm-module-dep", shards["pinned"]["ref"])
        for item in shards["lane_classes"].values():
            self.assertNotIn("perm-module-dep", item["everywhere"])


if __name__ == "__main__":
    unittest.main()
