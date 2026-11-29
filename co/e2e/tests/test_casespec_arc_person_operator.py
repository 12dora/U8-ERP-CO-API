"""人员对应操作员用例 `archive-person-operator` 的登记、SQL 守卫和一轮回放（假桥 + 假库）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import arc_person_operator as mod
from co.e2e.casespec import arc_person_operator_sql as sqlmod
from co.e2e.casespec.arc_write import CORE_HANDLERS
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.runner import _HANDLERS
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAME = "archive-person-operator"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _World:
    """两个自由人员、操作员列表；send 按路由改对应表，guarded 按 SQL 关键字应答。"""

    def __init__(self, persons: int = 2, users: tuple[dict, ...] | None = None, broken: str = "") -> None:
        self.persons = ["ZZP1", "ZZP2"][:persons]
        self.users = users if users is not None else (
            {"code": "op001", "state": 0, "person_code": None},
            {"code": "ZZU1", "state": 0, "person_code": None},
        )
        self.broken = broken  # no_unlink：解除不生效
        self.link: tuple[str, str] | None = None
        self.calls: list[tuple[str, dict]] = []
        self.replays: dict[str, dict] = {}

    def guarded(self, _env: object, query: str, _label: str) -> str:
        if "TOP (2)" in query:
            return "".join(f"ROW:{code}\n" for code in self.persons)
        if "UserHrPersonContro" in query:
            return self._counts(query)
        raise AssertionError("没有料到的 SQL：" + query[:80])

    def _counts(self, query: str) -> str:
        pair = person = user = 0
        if self.link is not None:
            person_hit = f"N'{self.link[0]}'" in query
            user_hit = f"N'{self.link[1]}'" in query
            pair, person, user = int(person_hit and user_hit), int(person_hit), int(user_hit)
        return f"ROW:{pair}|{person}|{user}\n"

    def send(self, _env: object, op: str, body: dict) -> tuple[int, dict]:
        self.calls.append((op, dict(body)))
        if op == "list":
            return 200, {"ok": True, "items": list(self.users)}
        if op == "get":
            person = self.link[0] if self.link and self.link[1] == body["code"] else None
            return 200, {"ok": True, "fields": {"person_code": person}}
        return self._write(body)

    def _refuse(self, action: str, person: str, user: str) -> tuple[int, dict] | None:
        if person == "ZZNOPER99" or (action == "link" and user == "ZZNOUSR99"):
            return 404, {"code": "not_found"}
        if action == "link" and self.link is not None and (self.link[0] == person or self.link[1] == user):
            return 409, {"code": "state_mismatch"}
        if action == "unlink" and self.link != (person, user):
            return 409, {"code": "state_mismatch"}
        return None

    def _write(self, body: dict) -> tuple[int, dict]:
        action, person, user = body["action"], body["person"], body["user"]
        if action not in ("link", "unlink"):
            return 400, {"code": "bad_request"}
        key = body.get("idempotency_key")
        if key in self.replays:
            return 200, self.replays[key]
        refused = self._refuse(action, person, user)
        if refused is not None:
            return refused
        reply = {"ok": True, "person": person, "user": user, "linked": action == "link"}
        if body.get("dry_run"):
            return 200, {**reply, "dry_run": True, "mode": "rollback"}
        if action == "link":
            self.link = (person, user)
        elif self.broken != "no_unlink":
            self.link = None
        if key:
            self.replays[key] = reply
        return 200, reply


def _run(world: _World) -> tuple[str, str]:
    (spec,) = mod.personoperator_cases()
    env = SimpleNamespace(operator=SimpleNamespace(code="op001"), today="2026-09-28")
    with mock.patch.object(mod, "run_guarded", world.guarded), mock.patch.object(mod, "send", world.send):
        return mod.step_personoperator(env, spec, spec.steps[0])


class CatalogTests(unittest.TestCase):
    def test_case_registered(self) -> None:
        (spec,) = mod.personoperator_cases()
        self.assertEqual(spec.name, _NAME)
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertTrue(spec.requires_login)
        self.assertIn("/v1/archives/person_operator", spec.routes)
        self.assertLessEqual({"arc:person", "arc:operator", "arc:write"}, auto_tags(spec))
        self.assertIs(CORE_HANDLERS["core_personoperator"], mod.step_personoperator)
        self.assertIs(_HANDLERS["core_personoperator"], mod.step_personoperator)

    def test_sql_passes_the_guard(self) -> None:
        for sql in (sqlmod.free_persons_sql(), sqlmod.link_count_sql("ZZP1", "ZZU1")):
            self.assertEqual(sql_block_reason(sql), "")
            self.assertNotIn("UFSystem", sql)
        with self.assertRaises(ValueError):
            sqlmod.link_count_sql("a'b", "ZZU1")
        with self.assertRaises(ValueError):
            sqlmod.link_count_sql("ZZP1", "u'1")


class ReplayTests(unittest.TestCase):
    def test_full_round_leaves_nothing_linked(self) -> None:
        world = _World()
        verdict, note = _run(world)
        self.assertEqual(verdict, "PASS", note)
        self.assertIsNone(world.link)
        writes = [body for op, body in world.calls if op == mod._OP]
        self.assertTrue(any(body.get("dry_run") for body in writes))
        keyed = [body["idempotency_key"] for body in writes if "idempotency_key" in body]
        self.assertEqual(len(keyed), 2)
        self.assertEqual(keyed[0], keyed[1])
        # 登录操作员 op001 不会被挑来对应。
        self.assertTrue(all(body["user"] != "op001" for body in writes))

    def test_not_enough_persons_skips(self) -> None:
        verdict, note = _run(_World(persons=1))
        self.assertEqual(verdict, "SKIP", note)

    def test_no_free_operator_skips(self) -> None:
        users = ({"code": "op001", "state": 0, "person_code": None}, {"code": "ZZU1", "state": 0, "person_code": "P1"},
                 {"code": "ZZU2", "state": 1, "person_code": None})
        verdict, note = _run(_World(users=users))
        self.assertEqual(verdict, "SKIP", note)

    def test_unlink_not_landing_fails_and_reports_cleanup(self) -> None:
        world = _World(broken="no_unlink")
        verdict, note = _run(world)
        self.assertEqual(verdict, "FAIL")
        self.assertIn("解除后", note)


if __name__ == "__main__":
    unittest.main()
