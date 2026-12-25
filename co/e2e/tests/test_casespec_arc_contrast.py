"""发运方式、付款条件、对照表、账套清单和自定义项设置用例的登记、挑选 SQL 和一整轮的调用顺序。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import arc_contrast, ops_run
from co.e2e.casespec.arc_contrast_sql import arc_contrast_pick_sql
from co.e2e.casespec.catalog import known_names
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_ARCHIVES = tuple(name for name, _label in arc_contrast._TITLES)


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class CatalogTests(unittest.TestCase):
    def test_cases_registered(self) -> None:
        cases = arc_contrast.contrast_cases()
        self.assertEqual(len(cases), len(_ARCHIVES) + 2)
        for spec in cases:
            self.assertIn(spec.name, known_names())
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name), spec.name)

    def test_pick_sql_is_read_only(self) -> None:
        for archive in _ARCHIVES:
            self.assertEqual(sql_block_reason(arc_contrast_pick_sql(archive)), "", archive)
        with self.assertRaises(ValueError):
            arc_contrast_pick_sql("customer")


class _Fake:
    """按编码记账的假档案路由：get 返回表列名，删除后 404。"""

    def __init__(self) -> None:
        self.ops: list[tuple[str, str]] = []
        self.rows: dict[str, dict] = {}

    def send(self, _env: object, op: str, extra: dict) -> tuple[int, dict]:
        archive, code = extra["archive"], extra["code"]
        self.ops.append((op, code))
        if op in ("create", "update"):
            columns = arc_contrast._COLUMNS[archive]
            self.rows.setdefault(code, {}).update({columns[tag]: str(v) for tag, v in extra["fields"].items()})
            return 200, {"ok": True}
        if op == "delete":
            self.rows.pop(code, None)
            return 200, {"ok": True, "deleted": True}
        row = self.rows.get(code)
        return (200, {"ok": True, "fields": row}) if row else (404, {"ok": False, "code": "not_found"})


class CycleTests(unittest.TestCase):
    def _run(self, archive: str, fake: _Fake) -> str:
        rows, changed = arc_contrast.plan(archive, ["A", "B", "C"])
        with mock.patch.object(arc_contrast, "_send", fake.send):
            return arc_contrast.cycle_problem(object(), archive, rows, changed)

    def test_every_archive_completes(self) -> None:
        for archive in _ARCHIVES:
            fake = _Fake()
            self.assertEqual(self._run(archive, fake), "", archive)
            self.assertEqual(fake.rows, {}, archive)

    def test_sibling_removed_by_delete_is_reported(self) -> None:
        fake = _Fake()
        plain = fake.send

        def wipe_all(env: object, op: str, extra: dict) -> tuple[int, dict]:
            result = plain(env, op, extra)
            if op == "delete":
                fake.rows.clear()
            return result

        fake.send = wipe_all
        self.assertIn("同组记录", self._run("inventory_position", fake))


if __name__ == "__main__":
    unittest.main()
