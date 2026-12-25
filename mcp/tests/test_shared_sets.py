"""MCP 与 API 分包发布各存一份的运营指标分节，按共享夹具核对。令牌声明解析见 co/client/tests/test_claim_mirrors.py。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path

from u8co_mcp.mgmt_tools import OPS_SECTIONS

_FIXTURES = Path(__file__).resolve().parents[2] / "co/client/tests/fixtures"
_SETS = json.loads((_FIXTURES / "kind_sets.json").read_text(encoding="utf-8"))


class SharedSetTests(unittest.TestCase):
    def test_ops_sections(self):
        self.assertEqual(OPS_SECTIONS, tuple(_SETS["mgmt_ops_sections"]))
