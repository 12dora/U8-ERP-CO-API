"""不合格品记录单（scrap_record）、不合格品处理单（scrap_disposal）的类型集合。不连接服务器。"""

from __future__ import annotations

import unittest

from co.client.tests.test_u8co_update_close_gen import _assert_arap_last
from co.client.u8co_kinds import (
    CLOSABLE_KINDS,
    CREATABLE_KINDS,
    DELETABLE_KINDS,
    GENERATABLE_KINDS,
    KIND_NAMES,
    SCRAP_KINDS,
    UPDATABLE_KINDS,
    VERIFIABLE_KINDS,
)


class ScrapKindTests(unittest.TestCase):
    def test_kind_sets(self) -> None:
        _assert_arap_last(self)
        self.assertEqual(SCRAP_KINDS, ("scrap_record", "scrap_disposal"))
        for kind in SCRAP_KINDS:
            for group in (KIND_NAMES, CREATABLE_KINDS, UPDATABLE_KINDS, DELETABLE_KINDS, VERIFIABLE_KINDS):
                self.assertEqual(group.count(kind), 1)
            self.assertNotIn(kind, CLOSABLE_KINDS)
            self.assertNotIn(kind, GENERATABLE_KINDS)


if __name__ == "__main__":
    unittest.main()
