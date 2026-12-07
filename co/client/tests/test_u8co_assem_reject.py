"""组装单、拆卸单（assembly / disassembly）和到货拒收单（arrival_reject）的类型集合与来源。不连接服务器。"""

from __future__ import annotations

import unittest

from co.client.tests.test_u8co_update_close_gen import _assert_arap_last
from co.client.u8co_kinds import (
    CLOSABLE_KINDS,
    CREATABLE_KINDS,
    DELETABLE_KINDS,
    GENERATABLE_KINDS,
    KIND_NAMES,
    UPDATABLE_KINDS,
    VERIFIABLE_KINDS,
    check_source,
)


class AssemRejectKindTests(unittest.TestCase):
    def test_kit_kinds(self) -> None:
        _assert_arap_last(self)
        for kind in ("assembly", "disassembly"):
            for group in (KIND_NAMES, CREATABLE_KINDS, UPDATABLE_KINDS, DELETABLE_KINDS, VERIFIABLE_KINDS):
                self.assertIn(kind, group)
            self.assertNotIn(kind, CLOSABLE_KINDS)
            self.assertNotIn(kind, GENERATABLE_KINDS)

    def test_reject_kind(self) -> None:
        kind = "arrival_reject"
        for group in (KIND_NAMES, UPDATABLE_KINDS, DELETABLE_KINDS, VERIFIABLE_KINDS, GENERATABLE_KINDS):
            self.assertIn(kind, group)
        self.assertNotIn(kind, CREATABLE_KINDS)
        self.assertNotIn(kind, CLOSABLE_KINDS)
        self.assertEqual(check_source(kind, "arrival"), "arrival")
        with self.assertRaises(ValueError):
            check_source(kind, "purchase_order")

    def test_no_duplicates(self) -> None:
        self.assertEqual(len(KIND_NAMES), len(set(KIND_NAMES)))


if __name__ == "__main__":
    unittest.main()
