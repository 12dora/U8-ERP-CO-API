"""通用报表用例：后台任务写库时换月份重试，组件自己写库时仍判失败。"""

from __future__ import annotations

import types
import unittest
from unittest import mock

from co.e2e.casespec import rpt_uap


def _run(ok_from: int) -> tuple[tuple, list[dict]]:
    seen: list[dict] = []

    def call(_env: object, _name: str, extra: dict) -> tuple[int, dict]:
        seen.append(extra)
        ok = len(seen) >= ok_from
        return 200, {"readonly_check": {"ok": ok, "changed_tables": [] if ok else ["T1"]}, "total": 0}

    with mock.patch.object(rpt_uap, "_call", call):
        return rpt_uap._clean_run(types.SimpleNamespace(today="2026-03-15")), seen


class CleanRunTests(unittest.TestCase):
    def test_background_write_retries_another_month(self) -> None:
        (body, status, _payload, note), seen = _run(2)
        self.assertEqual((status, body["filters"]["dDate"]), (200, ["2026-01-01", "2026-01-31"]))
        self.assertIn("T1", note)
        self.assertEqual(len(seen), 2)

    def test_component_that_always_writes_fails(self) -> None:
        (_body, status, _payload, note), seen = _run(99)
        self.assertEqual((status, len(seen)), (0, 3))
        self.assertIn("T1", note)


if __name__ == "__main__":
    unittest.main()
