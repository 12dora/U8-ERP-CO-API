"""类型名单与 API 一侧镜像共用同一份夹具（api/tests/test_co_arap_sets.py 读同一个文件）。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path

from co.client.u8co_kinds import ARAP_AUDIT_KINDS, ARAP_FLAGS, NOTE_KINDS

_SETS = json.loads((Path(__file__).parent / "fixtures" / "arap_sets.json").read_text(encoding="utf-8"))


class ArapSetsTests(unittest.TestCase):
    def test_flags(self) -> None:
        self.assertEqual(ARAP_FLAGS, tuple(_SETS["arap_flags"]))

    def test_audit_kinds(self) -> None:
        self.assertEqual(sorted(ARAP_AUDIT_KINDS), sorted(_SETS["arap_audit_kinds"]))

    def test_note_kinds(self) -> None:
        self.assertEqual(NOTE_KINDS, tuple(_SETS["note_kinds"]))
