"""材料出库单参照限额领料单：客户端正文与命令行解析。"""

from __future__ import annotations

import argparse
import json
import tempfile
import unittest
from pathlib import Path

from co.client.u8co_cli import _gen_draft
from co.client.u8co_kinds import GENERATE_SOURCES, SOURCE_TYPES

_LINES = [{"source_line_id": 1, "quantity": -2}]


def _draft(kind: str, source: str, body: dict) -> object:
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder) / "draft.json"
        path.write_text(json.dumps(body), encoding="utf-8")
        return _gen_draft(argparse.Namespace(type=kind, source_type=source, file=str(path)))


class LimitIssueGenTest(unittest.TestCase):
    def test_source_is_listed(self) -> None:
        self.assertIn("limit_issue", GENERATE_SOURCES["material_out"])
        self.assertIn("limit_issue", SOURCE_TYPES)

    def test_split_by_from_file(self) -> None:
        draft = _draft("material_out", "limit_issue", {"lines": _LINES, "split_by": ["cdepcode"]})
        self.assertEqual((draft.lines, draft.split_by), (_LINES, ["cdepcode"]))
        self.assertIsNone(_draft("material_out", "limit_issue", {"lines": _LINES}).split_by)
        with self.assertRaises(SystemExit):
            _draft("material_out", "material_app", {"lines": _LINES, "split_by": ["cdepcode"]})


if __name__ == "__main__":
    unittest.main()
