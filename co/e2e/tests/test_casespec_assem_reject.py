"""组装单、拆卸单、到货拒收单（assem_reject）用例的登记、接线、正文和补偿。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec.assem_reject import AR_BUILDERS, AR_CLEANUP, ar_cases
from co.e2e.casespec.assem_reject_sql import AR_PACKS, ar_samples
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.env import Env
from co.e2e.casespec.picks import pick_keys
from co.e2e.casespec.runner import _CLEANUP, _HANDLERS
from co.e2e.casespec.steps import _make
from co.e2e.casespec.wiring import EDIT_BUILDERS, EDIT_PACKS, edit_samples, edit_sql, has_edit
from co.e2e.tests import support

_NAMES = ["assembly-cycle", "disassembly-cycle", "arrival-reject-cycle"]
_BAG = {
    "asm_wh": "W01", "asm_a": "I0001", "asm_b": "I0002", "asm_dep": "D901", "asm_line": "701",
    "asm_added": "702", "asm_kitline": "700",
    "arj_ven": "V900001", "arj_inv": "I0001", "arj_wh": "W01", "arj_dep": "D901", "arj_pt": "01",
    "arj_line": "801", "arj_rline": "802",
}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env(focus: str = "") -> Env:
    env = Env(None, None, None, "2026-09-28", "2026", "", dict(_BAG))  # type: ignore[arg-type]
    env.focus = focus
    return env


class AssemRejectCaseTests(unittest.TestCase):
    def test_registered_once_and_wired(self) -> None:
        names = known_names()
        for name in _NAMES:
            self.assertEqual(names.count(name), 1, name)
            self.assertIs(_CLEANUP[name], AR_CLEANUP[name])
        self.assertEqual([spec.name for spec in ar_cases()], _NAMES)
        for pack in AR_PACKS:
            self.assertIn(pack, EDIT_PACKS)
        sampled = {name for name, _sql in edit_samples()}
        self.assertTrue({name for name, _sql in ar_samples()} <= sampled)

    def test_needs_are_picked_and_steps_resolve(self) -> None:
        keys = set(pick_keys())
        for spec in ar_cases():
            self.assertTrue(spec.optional and spec.requires_login)
            for need in spec.needs:
                self.assertIn(need, keys)
            for step in spec.steps:
                self.assertIn(step.kind, _HANDLERS)
                if step.kind in ("apply", "create"):
                    self.assertIs(_make(step.sql_name), AR_BUILDERS[step.sql_name])
                    self.assertIs(EDIT_BUILDERS[step.sql_name], AR_BUILDERS[step.sql_name])
                if step.kind in ("pred", "stash"):
                    self.assertTrue(has_edit(step.sql_name), step.sql_name)
                    self.assertIn("ROW:", edit_sql(step.sql_name, "100", dict(_BAG)))

    def test_kit_bodies(self) -> None:
        made = AR_BUILDERS["asm_new"](_env())
        self.assertEqual(made["type"], "assembly")
        self.assertEqual([(row["bAVType"], row["cInvCode"]) for row in made["lines"]], [("套件", "I0002"), ("散件", "I0001")])
        split = AR_BUILDERS["dis_new"](_env())
        self.assertEqual([row["cInvCode"] for row in split["lines"]], ["I0001", "I0002"])
        upd = AR_BUILDERS["asm_upd"](_env("9"))
        self.assertEqual((upd["id"], upd["lines"][0]["line_id"]), (9, 701))
        add = AR_BUILDERS["asm_add"](_env("9"))
        self.assertEqual([(row["op"], row["bAVType"], row["cInvCode"]) for row in add["lines"]], [("add", "散件", "I0001")])
        swap = AR_BUILDERS["dis_swap"](_env("9"))
        ops = [(row["op"], row.get("line_id"), row.get("cInvCode")) for row in swap["lines"]]
        self.assertEqual(ops, [("delete", 702, None), ("delete", 700, None), ("add", None, "I0001")])

    def test_reject_bodies(self) -> None:
        arr = AR_BUILDERS["arj_arr_new"](_env())
        self.assertEqual((arr["type"], arr["head"]["cvencode"], arr["lines"][0]["iquantity"]), ("arrival", "V900001", 3))
        gen = AR_BUILDERS["arj_gen"](_env("5"))
        self.assertEqual((gen["type"], gen["source_type"], gen["id"]), ("arrival_reject", "arrival", 5))
        self.assertEqual(gen["lines"], [{"source_line_id": 801, "quantity": 2}])
        upd = AR_BUILDERS["arj_upd"](_env("6"))
        self.assertEqual(upd["lines"], [{"op": "update", "line_id": 802, "iquantity": 1}])

    def test_bad_codes_refused(self) -> None:
        env = _env()
        env.bag["asm_wh"] = "W 01'"
        with self.assertRaises(ValueError):
            AR_BUILDERS["asm_new"](env)

    def test_cleanup_order(self) -> None:
        # 补偿先删拒收单再删到货单；读到 bag 里没有 id 时什么都不做。
        self.assertIn("没有新建的单据", AR_CLEANUP["arrival-reject-cycle"](_env(), "arrival-reject-cycle"))


if __name__ == "__main__":
    unittest.main()
