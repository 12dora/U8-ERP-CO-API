"""写路由权限用例（perm_write）：登记、SQL 守卫与注入、预演映像核对。不连接服务器。"""

from __future__ import annotations

import unittest

from co.e2e.casespec import ops_run
from co.e2e.casespec import perm_write as pw
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.perm_write_sql import (
    bus_set_sql,
    grant_sql,
    option_set_sql,
    perm_write_samples,
    state_sql,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("perm-write-positions", "perm-write-project-field", "perm-write-mixed-preview")


class PermWriteTests(unittest.TestCase):
    def test_registered_and_exclusive(self) -> None:
        for name in _NAMES:
            self.assertIn(name, known_names())
            self.assertIn(name.replace("-", "_"), ops_run._ops())
        for spec in pw.perm_write_cases():
            self.assertTrue(spec.exclusive)
            self.assertIn("perm", spec.tags)

    def test_sql_passes_guard(self) -> None:
        # 取样要读配置里的账套库名：装示例配置，不依赖本机的 e2e.json。
        support.install()
        self.addCleanup(support.reset)
        names = {name for name, _query in sample_sql()}
        for name, query in perm_write_samples():
            self.assertIn(name, names)
            self.assertFalse(sql_block_reason(query), name)

    def test_sql_rejects_injection(self) -> None:
        bad = (
            lambda: grant_sql("op", "warehouse", "W'; DROP TABLE x--"),
            lambda: grant_sql("op", "inventory", "W01"),
            lambda: bus_set_sql("warehouse", "1; DROP TABLE x"),
            lambda: option_set_sql("position", "True'--"),
        )
        for call in bad:
            with self.assertRaises(ValueError):
                call()
        self.assertIn("N'o''p'", state_sql("o'p"))

    def test_hidden_preview(self) -> None:
        want = {"dispatch": 1, "sale_return": 2}
        docs = [{"type": kind, "id": ident, "state": "no_permission"} for kind, ident in want.items()]
        made = {"type": "sale_invoice", "id": 3, "state": "no_permission"}
        self.assertEqual(pw._hidden_problem([*docs, made], want, "sale_invoice"), "")
        bad = (
            [docs[0], made],
            [docs[0], {**docs[1], "head": {}}, made],
            [docs[0], {**docs[1], "state": "exists"}, made],
            docs,
            [*docs, {**made, "id": 0}],
            [*docs, {**made, "id": None}],
            [*docs, {**made, "state": "exists"}],
            [*docs, made, {**made, "id": 4}],
        )
        for found in bad:
            with self.subTest(found=found):
                self.assertTrue(pw._hidden_problem(found, want, "sale_invoice"))


if __name__ == "__main__":
    unittest.main()
