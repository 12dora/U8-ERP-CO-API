"""写路由权限用例（perm_write）：登记、SQL 守卫与注入、预演映像核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import perm_write as pw
from co.e2e.casespec import perm_write_gate as gate
from co.e2e.casespec import perm_write_gen as gen
from co.e2e.casespec import perm_write_granted as granted
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.perm_write_sql import (
    bus_set_sql,
    grant_sql,
    option_set_sql,
    other_pos_sql,
    perm_write_samples,
    state_sql,
)
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable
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

    def test_generate_cases_registered(self) -> None:
        for spec in gen.perm_write_gen_cases():
            self.assertIn(spec.name, known_names())
            self.assertIn(spec.name.replace("-", "_"), ops_run._ops())
            self.assertTrue(spec.exclusive)

    def test_granted_requires_every_right(self) -> None:
        self.assertIn("perm-write-gate-granted", known_names())
        self.assertIn("perm_write_gate_granted", ops_run._ops())
        held = set(granted.GRANTED)
        self.assertEqual(granted.rights_problem(held), "")
        self.assertIn("PU0305", granted.rights_problem(held - {"PU0305"}))
        self.assertIn(granted.UNGRANTED, granted.rights_problem(held | {granted.UNGRANTED}))

    def _probe(self, answer: tuple[int, str, str], body):
        """受限操作员的生单探测得到 answer 时 body 的结果。"""
        status, code, message = answer

        def call(_env, _op, _route: str, extra: dict) -> tuple[int, dict]:
            self.assertTrue(extra["dry_run"])
            if extra["type"] == "dispatch":
                self.assertTrue(extra["lines"])
            return status, {"code": code, "message": message}

        op, snap = object(), {"functions": list(granted.GRANTED)}
        run = SimpleNamespace(env=None)
        with mock.patch.object(gate, "call_as", call), mock.patch.object(gen, "_restricted", lambda _run: (op, snap)), \
                mock.patch.object(granted, "_restricted", lambda _run: (op, snap)):
            return body(run), op

    def test_generate_cases_probe_their_own_operation(self) -> None:
        refused = (403, "no_permission", "没有销售出库单新增（ASM0202）权限")
        with self.assertRaises(_NotApplicable):
            self._probe(refused, lambda run: gen._writer(run, {}))
        found, op = self._probe((404, "not_found", "单据不存在"), lambda run: gen._writer(run, {}))
        self.assertIs(found[0], op)

    def test_granted_probe_fails_on_unexpected_answers(self) -> None:
        refused = (403, "no_permission", f"没有发货单新增（{granted.UNGRANTED}）权限")
        found, op = self._probe(refused, granted._holder)
        self.assertIs(found, op)
        with self.assertRaises(_NotApplicable):
            self._probe((404, "not_found", "单据不存在"), granted._holder)
        for answer in ((500, "internal", "出错"), (503, "u8_unavailable", "忙"), (403, "no_permission", "没有权限")):
            with self.subTest(answer=answer), self.assertRaises(_Fail):
                self._probe(answer, granted._holder)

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
            lambda: other_pos_sql("W01", "A'--"),
        )
        for call in bad:
            with self.assertRaises(ValueError):
                call()
        self.assertIn("N'o''p'", state_sql("o'p"))
        self.assertIn("cSysID = N'SA' AND cName = N'bAuth_Cus'", state_sql("op", ("customer",)))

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
