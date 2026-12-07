"""领料申请单（material_app）用例的登记、接线、正文和回读 SQL。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.env import Env
from co.e2e.casespec.material_app import (
    MA_BUILDERS,
    MA_CLEANUP,
    ma_bad_date,
    ma_cases,
    ma_gen_mo,
    ma_gen_out,
    ma_new,
    ma_upd,
    ma_upd_mo,
)
from co.e2e.casespec.material_app_sql import MA_PACKS, ma_sql
from co.e2e.casespec.picks import pick_keys
from co.e2e.casespec.runner import _CLEANUP, _HANDLERS
from co.e2e.casespec.steps import _make
from co.e2e.casespec.wiring import EDIT_BUILDERS, EDIT_PACKS, edit_sql, has_edit
from co.e2e.tests import support

_NAMES = ["material-app-cycle", "material-app-generate"]
_BAG = {
    "ma_wh": "W01", "ma_inv": "I0001", "ma_inv2": "I0002", "ma_dep": "D901", "ma_line": "701",
    "mo_alloc": "800", "mo_alloc_line": "801", "mo_alloc_wh": "W01", "ma_mo_line": "702",
}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env(focus: str = "", **extra: str) -> Env:
    bag = dict(_BAG)
    bag.update(extra)
    env = Env(None, None, None, "2026-09-28", "2026", "", bag)  # type: ignore[arg-type]
    env.focus = focus
    return env


class MaterialAppCaseTests(unittest.TestCase):
    def test_registered_once_and_wired(self) -> None:
        names = known_names()
        for name in _NAMES:
            self.assertEqual(names.count(name), 1, name)
            self.assertIs(_CLEANUP[name], MA_CLEANUP[name])
        self.assertEqual([spec.name for spec in ma_cases()], _NAMES)
        for pack in MA_PACKS:
            self.assertIn(pack, EDIT_PACKS)

    def test_needs_are_picked_and_steps_resolve(self) -> None:
        keys = set(pick_keys())
        for spec in ma_cases():
            self.assertTrue(spec.optional and spec.requires_login)
            for need in spec.needs:
                self.assertIn(need, keys)
            for step in spec.steps:
                self.assertIn(step.kind, _HANDLERS)
                if step.kind in ("apply", "create"):
                    self.assertIs(_make(step.sql_name), MA_BUILDERS[step.sql_name])
                    self.assertIs(EDIT_BUILDERS[step.sql_name], MA_BUILDERS[step.sql_name])
                if step.kind in ("pred", "stash"):
                    self.assertTrue(has_edit(step.sql_name), step.sql_name)
                    self.assertIn("ROW:", edit_sql(step.sql_name, "100", dict(_BAG)))

    def test_generate_case_checks_mo_update_and_issue(self) -> None:
        steps = ma_cases()[1].steps
        refused = [step for step in steps if step.sql_name == "ma_upd_mo"]
        self.assertEqual([(step.status, step.code) for step in refused], [(409, "state_mismatch")])
        self.assertEqual([step.code for step in steps if step.sql_name == "ma_iss" and step.kind == "pred"],
                         ["plus1:ma_iss", "same:ma_iss"])


class MaterialAppBodyTests(unittest.TestCase):
    def test_create_and_update_bodies(self) -> None:
        body = ma_new(_env())
        self.assertEqual(body["lines"], [{"cInvCode": "I0001", "iQuantity": 1, "cWhCode": "W01"}])
        self.assertEqual(ma_bad_date(_env())["head"]["dDate"], "bad-date")
        edit = ma_upd(_env("900"))
        self.assertEqual([line["op"] for line in edit["lines"]], ["update", "add"])
        self.assertEqual((edit["id"], edit["lines"][0]["line_id"]), (900, 701))
        self.assertEqual(ma_upd_mo(_env("900")), {"type": "material_app", "id": 900, "head": {"cMemo": "CO桥回归改"}})

    def test_generate_bodies(self) -> None:
        app = ma_gen_mo(_env("800"))
        self.assertEqual((app["id"], app["source_type"], app["lines"]), (800, "production_order",
                                                                        [{"source_line_id": 801, "quantity": 1}]))
        out = ma_gen_out(_env("900"))
        self.assertEqual((out["type"], out["source_type"], out["lines"][0]["source_line_id"]),
                         ("material_out", "material_app", 702))

    def test_bad_picks_refused(self) -> None:
        with self.assertRaises(ValueError):
            ma_new(_env(ma_wh="W'01"))
        with self.assertRaises(ValueError):
            ma_upd(_env("abc"))

    def test_issue_readback_uses_picked_component(self) -> None:
        sql = ma_sql("ma_iss", "100", {"mo_alloc_line": "801"})
        self.assertIn("IssQty", sql)
        self.assertIn("AllocateId = 801", sql)


if __name__ == "__main__":
    unittest.main()
