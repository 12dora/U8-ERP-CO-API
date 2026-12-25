"""生产订单子件增删改用例（mo_comps）的登记和按改动选用例（分片位置在 test_shards_local）。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import mo_comps as mc
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.picks import pick_keys
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class RegistrationTests(unittest.TestCase):
    def test_registered_with_op(self) -> None:
        cases = mc.mo_comps_cases()
        self.assertEqual([c.name for c in cases], list(mc.NAMES))
        for spec in cases:
            self.assertEqual(known_names().count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
            self.assertTrue(spec.optional and "bom" in spec.tags)
            for need in spec.needs:
                self.assertIn(need, set(pick_keys()))

    def test_issued_case_needs_material_out(self) -> None:
        issued = {c.name: c for c in mc.mo_comps_cases()}["mo-components-delete-issued"]
        self.assertIn("/v1/vouchers/generate", issued.routes)
        self.assertTrue(issued.data)

    def test_bridge_change_selects_the_cases(self) -> None:
        for path in ("co/bridge/src/MoComp.cs", "co/bridge/src/MoOrderU8.cs", "api/u8co_api/co_models_mo_comps.py"):
            chosen = select_changed([path], list(known_names()))
            for name in mc.NAMES:
                self.assertIn(name, chosen)


if __name__ == "__main__":
    unittest.main()
