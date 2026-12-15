"""组合写入步骤禁带字段：与 API 共用同一份夹具。"""

import json
import unittest
from pathlib import Path

from co.client.u8co_compose import STEP_FORBIDDEN_KEYS

_SETS = json.loads((Path(__file__).parent / "fixtures" / "compose_sets.json").read_text(encoding="utf-8"))


class ComposeSetsTest(unittest.TestCase):
    def test_step_forbidden_keys(self) -> None:
        self.assertEqual(STEP_FORBIDDEN_KEYS, frozenset(_SETS["step_forbidden_keys"]))


if __name__ == "__main__":
    unittest.main()
