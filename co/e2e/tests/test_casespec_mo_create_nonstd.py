"""非标准、带子件的生产订单新增用例的登记、接线和正文。不连接服务器。"""

from __future__ import annotations

import json
import unittest

from co.e2e import shard_assign
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.env import Env
from co.e2e.casespec.mo_create_nonstd import MON_BUILDERS, MON_CLEANUP, mon_cases, mon_comps, mon_mix, mon_new, mon_qm, mon_std
from co.e2e.casespec.mo_create_nonstd_sql import mon_sql
from co.e2e.casespec.picks import pick_keys
from co.e2e.casespec.runner import _CLEANUP, _HANDLERS
from co.e2e.casespec.steps import _make
from co.e2e.casespec.wiring import has_edit
from co.e2e.tests import support

_NAMES = ("mo-create-nonstd", "mo-create-components", "mo-create-components-std")
_BAG = {
    "moc_inv": "P001", "moc_dept": "D01", "moc_type": "1", "moc_bom_from": "2026-01-21", "moc_bom_to": "2099-12-31",
    "mon_inv": "P002", "mon_c1": "M001", "mon_c2": "M002", "mon_wh": "W01", "mon_mo": "100", "mon_mod": "101",
}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env() -> Env:
    return Env(None, None, None, "2026-09-28", "2026", "", dict(_BAG))  # type: ignore[arg-type]


class NonstdCaseTests(unittest.TestCase):
    @unittest.skipUnless(shard_assign.DEFAULT_FILE.is_file(), "没有私有 shards.json")
    def test_registered_once_on_the_seed_lane_with_cleanup(self) -> None:
        names = known_names()
        shards = json.loads(shard_assign.DEFAULT_FILE.read_text("utf-8"))
        self.assertEqual(tuple(spec.name for spec in mon_cases()), _NAMES)
        for name in _NAMES:
            self.assertEqual(names.count(name), 1, name)
            self.assertIn(name, shards["lanes"]["seed"])
            self.assertIs(_CLEANUP[name], MON_CLEANUP[name])

    def test_needs_are_picked_and_steps_resolve(self) -> None:
        keys = set(pick_keys())
        for spec in mon_cases():
            self.assertLessEqual(set(spec.needs), keys, spec.name)
            for step in spec.steps:
                self.assertIn(step.kind, _HANDLERS, spec.name)
                if step.kind == "apply":
                    self.assertIs(_make(step.sql_name), MON_BUILDERS[step.sql_name])
                if step.kind in ("pred", "stash"):
                    self.assertTrue(has_edit(step.sql_name), step.sql_name)

    def test_every_case_deletes_what_it_made(self) -> None:
        for spec in mon_cases():
            tail = spec.steps[-3:]
            self.assertEqual([step.route.rsplit("/", 1)[-1] for step in tail[:2]], ["delete", "load"], spec.name)
            self.assertEqual((tail[2].sql_name, tail[2].code), ("moc_gone", "eq:0"))

    def test_bodies(self) -> None:
        line = mon_new(_env())["lines"][0]
        self.assertEqual((line["mo_class"], line["inv_code"], line["due_date"]), (2, "P002", "2026-09-30"))
        self.assertFalse({"mo_type", "components"} & set(line))
        comps = mon_comps(_env())["lines"][0]["components"]
        self.assertEqual([comp["inv_code"] for comp in comps], ["M001", "M002"])
        self.assertNotIn("qty", comps[1])
        self.assertNotIn("mo_class", mon_std(_env())["lines"][0])
        self.assertEqual(["components" in row for row in mon_mix(_env())["lines"]], [True, False])
        self.assertEqual(mon_qm(_env())["lines"], [{"source_line_id": 101, "quantity": 1}])

    def test_readback_rejects_unsafe_values(self) -> None:
        self.assertIn("a.SortSeq = 15", mon_sql("mon_comp2", "100", {"mon_wh": "W01"}))
        with self.assertRaises(ValueError):
            mon_sql("mon_comp1", "100", {"mon_wh": "W'1"})
        with self.assertRaises(ValueError):
            mon_sql("mon_line", "0", {})


if __name__ == "__main__":
    unittest.main()
