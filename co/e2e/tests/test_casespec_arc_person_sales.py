"""人员设置 / 取消业务员用例 `archive-person-salesperson` 的登记、SQL 守卫和一轮回放（假桥 + 假库）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import arc_person_sales as mod
from co.e2e.casespec.arc_write import CORE_HANDLERS
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.runner import _HANDLERS
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.testdata import value as td
from co.e2e.tests import support

_NAME = "archive-person-salesperson"
_TODAY = "2026-09-28"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _World:
    """一个人员：标志位、Person 行（部门）；send 按路由改它，guarded 按 SQL 关键字应答。"""

    def __init__(self, taken: bool = False, kind: str = "ok") -> None:
        self.taken = taken
        self.kind = kind  # ok / keeps_person / wrong_dept
        self.exists = False
        self.flag = "0"
        self.person_dept = ""
        self.calls: list[tuple[str, dict]] = []
        self.replays: dict[str, dict] = {}

    def guarded(self, _env: object, query: str, _label: str) -> str:
        if "(VALUES" in query:
            return "" if self.taken else "ROW:ZZP1\n"
        if "bPsnPerson" in query:
            if not self.exists:
                return ""
            rows = "1" if self.person_dept else "0"
            return f"ROW:{self.flag}|{rows}|{self.person_dept}\n"
        if "COUNT(*)" in query:
            return f"ROW:{1 if self.exists else 0}\n"
        raise AssertionError("没有料到的 SQL：" + query[:80])

    def send(self, _env: object, op: str, body: dict) -> tuple[int, dict]:
        self.calls.append((op, dict(body)))
        if op == "create":
            self.exists, self.flag, self.person_dept = True, "1", td("archives.person.dept")
            return 200, {"ok": True, "code": body["code"]}
        if op == "delete":
            self.exists = False
            return 200, {"ok": True, "deleted": True}
        return self._sales(body)

    def _sales(self, body: dict) -> tuple[int, dict]:
        flag = body["salesperson"]
        if body["code"] != "ZZP1":
            return 404, {"code": "not_found"}
        if not isinstance(flag, bool):
            return 400, {"code": "bad_request"}
        key = body.get("idempotency_key")
        if key in self.replays:
            return 200, self.replays[key]
        current = self.flag == "1"
        if "expect" in body and body["expect"] != current:
            return 409, {"code": "state_mismatch"}
        if flag and body.get("dept") == "ZZNODEPT":
            return 409, {"code": "dept_invalid"}
        reply = {"ok": True, "archive": "person", "code": body["code"], "salesperson": flag, "changed": current != flag}
        if body.get("dry_run"):
            return 200, {**reply, "dry_run": True, "mode": "validate"}
        if current != flag:
            self._apply(body, flag)
        if key:
            self.replays[key] = reply
        return 200, reply

    def _apply(self, body: dict, flag: bool) -> None:
        self.flag = "1" if flag else "0"
        self.person_dept = (body.get("dept") or td("archives.person.dept")) if flag else ""
        if self.kind == "keeps_person" and not flag:
            self.person_dept = "D901"
        if self.kind == "wrong_dept" and flag:
            self.person_dept = "OTHER"


def _run(world: _World) -> tuple[str, str]:
    spec = mod.personsales_cases()[0]
    env = SimpleNamespace(today=_TODAY)
    with mock.patch.object(mod, "run_guarded", world.guarded), mock.patch.object(mod, "send", world.send):
        return mod.step_personsales(env, spec, spec.steps[0])


class CatalogTests(unittest.TestCase):
    def test_case_registered(self) -> None:
        (spec,) = mod.personsales_cases()
        self.assertEqual(spec.name, _NAME)
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertTrue(spec.requires_login)
        self.assertIn("/v1/archives/person_salesperson", spec.routes)
        self.assertIn("arc:person", auto_tags(spec))
        self.assertIs(CORE_HANDLERS["core_personsales"], mod.step_personsales)
        self.assertIs(_HANDLERS["core_personsales"], mod.step_personsales)

    def test_state_sql_passes_the_guard(self) -> None:
        sql = mod.state_sql("ZZP1")
        self.assertEqual(sql_block_reason(sql), "")
        self.assertIn("hr_hi_person", sql)
        self.assertIn("dbo.Person", sql)
        with self.assertRaises(ValueError):
            mod.state_sql("a'b")


class ReplayTests(unittest.TestCase):
    def test_full_round_and_cleanup(self) -> None:
        world = _World()
        verdict, note = _run(world)
        self.assertEqual(verdict, "PASS", note)
        self.assertFalse(world.exists)  # 自己建的人员已删
        flags = [(body["salesperson"], body.get("dry_run"), body.get("expect")) for op, body in world.calls if op == mod._OP]
        self.assertIn((False, True, None), flags)  # 预演取消
        self.assertIn((False, None, True), flags)  # 带 expect 取消
        self.assertIn((True, None, False), flags)  # 带 expect 设为业务员
        sent = [body for op, body in world.calls if op == mod._OP]
        self.assertTrue(any(body.get("dept") == td("archives.person.dept") and body.get("valid_date") == _TODAY for body in sent))
        keyed = [body["idempotency_key"] for body in sent if "idempotency_key" in body]
        self.assertEqual(len(keyed), 2)
        self.assertEqual(keyed[0], keyed[1])  # 同键重放

    def test_no_free_code_skips(self) -> None:
        verdict, note = _run(_World(taken=True))
        self.assertEqual(verdict, "SKIP", note)

    def test_person_row_left_behind_fails_and_still_cleans_up(self) -> None:
        world = _World(kind="keeps_person")
        verdict, note = _run(world)
        self.assertEqual(verdict, "FAIL")
        self.assertIn("取消后", note)
        self.assertFalse(world.exists)

    def test_wrong_department_fails(self) -> None:
        verdict, note = _run(_World(kind="wrong_dept"))
        self.assertEqual(verdict, "FAIL")
        self.assertIn("设为业务员后", note)


if __name__ == "__main__":
    unittest.main()
