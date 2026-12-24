"""时区写法解析的两份独立副本（events、mcp 分包发布）按同一份测试向量核对。API 的属主在 api/tests/test_config.py 核对。"""

from __future__ import annotations

import importlib.util
import json
import unittest
from datetime import datetime, timedelta
from pathlib import Path

_ROOT = Path(__file__).resolve().parents[3]
_VECTORS = json.loads((_ROOT / "co/client/tests/fixtures/zone_vectors.json").read_text(encoding="utf-8"))
_COPIES = ("events/u8co_events/zone.py", "mcp/u8co_mcp/zone.py")


def _load(path: str):
    spec = importlib.util.spec_from_file_location("zone_copy_" + path.split("/")[0], _ROOT / path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class ZoneMirrorTests(unittest.TestCase):
    def test_copies_match_the_vectors(self) -> None:
        for path in _COPIES:
            zone_of = _load(path).zone_of
            for case in _VECTORS["valid"]:
                with self.subTest(copy=path, zone=case["zone"], date=case["date"]):
                    noon = datetime.fromisoformat(case["date"] + "T12:00:00").replace(tzinfo=zone_of(case["zone"]))
                    self.assertEqual(noon.utcoffset(), timedelta(minutes=case["minutes"]))
            for raw in _VECTORS["invalid"]:
                with self.subTest(copy=path, raw=raw), self.assertRaises(ValueError):
                    zone_of(raw)


if __name__ == "__main__":
    unittest.main()
