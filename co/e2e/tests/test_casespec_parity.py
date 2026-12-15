"""新建、生单后的 parity 核对（casespec/parity 与 runner.walk 的钩子）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import parity, runner, stock_plus
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"


class _Client:
    def __init__(self, replies: list) -> None:
        self.replies = list(replies)
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, fields))
        reply = self.replies.pop(0)
        if isinstance(reply, Exception):
            raise reply
        return reply


def _env(client: _Client) -> Env:
    return Env(SimpleNamespace(), client, None, "2026-09-29", "2026", "", {})  # type: ignore[arg-type]


def _auth(_env: Env) -> dict:
    return {"acc": "a"}


_BAD = {"rule": "P01", "column": "dgatheringdate", "row": 5, "expected": "2026-10-01", "actual": "2026-09-01"}


class NoteTests(unittest.TestCase):
    def test_registers_only_successful_real_sales_documents(self) -> None:
        env = _env(_Client([]))
        parity.note_created(env, _GEN, {"type": "sale_invoice"}, 200, {"id": 7, "ids": [7, "8", 0, "x"]})
        parity.note_created(env, _CREATE, {"type": "dispatch"}, 200, {"id": "9"})
        parity.note_created(env, _GEN, {"type": "sale_return"}, 200, {"id": 10})
        parity.note_created(env, _CREATE, {"type": "sale_order"}, 409, {"id": 3})
        parity.note_created(env, _CREATE, {"type": "purchase_in"}, 200, {"id": 4})
        parity.note_created(env, "/v1/vouchers/update", {"type": "dispatch"}, 200, {"id": 5})
        parity.note_created(env, _CREATE, {"type": "dispatch", "dry_run": True}, 200, {"id": 6})
        parity.note_created(env, _CREATE, {"type": "dispatch"}, 200, {"id": 6, "dry_run": True})
        self.assertEqual(
            env.parity_docs,
            [("sale_invoice", 7), ("sale_invoice", 8), ("dispatch", 9), ("sale_return", 10)],
        )

    def test_env_without_pending_list_is_ignored(self) -> None:
        parity.note_created(SimpleNamespace(), _CREATE, {"type": "dispatch"}, 200, {"id": 1})


class VerdictTests(unittest.TestCase):
    def test_nothing_pending_makes_no_call(self) -> None:
        client = _Client([])
        self.assertEqual(parity.verdict(_env(client), _auth), "")
        self.assertEqual(parity.verdict(SimpleNamespace(), _auth), "")
        self.assertEqual(client.calls, [])

    def test_clean_documents_pass_and_list_is_cleared(self) -> None:
        client = _Client([{"items": [{"id": 7, "code": "A", "violations": []}], "missing": []}])
        env = _env(client)
        env.parity_docs.extend([("dispatch", 7), ("dispatch", 7)])
        self.assertEqual(parity.verdict(env, _auth), "")
        self.assertEqual(client.calls, [(parity.PARITY, {"acc": "a", "type": "dispatch", "ids": [7]})])
        self.assertEqual(env.parity_docs, [])

    def test_violation_fails_with_parity_prefix(self) -> None:
        client = _Client([{"items": [{"id": 7, "code": "FH01", "violations": [_BAD]}], "missing": []}])
        env = _env(client)
        env.parity_docs.append(("dispatch", 7))
        text = parity.verdict(env, _auth)
        self.assertTrue(text.startswith("parity："))
        self.assertIn("发货单 FH01 P01 dgatheringdate（行 5）", text)
        self.assertIn("应为 2026-10-01，实际 2026-09-01", text)

    def test_many_violations_are_summarised(self) -> None:
        items = [{"id": i, "violations": [_BAD]} for i in range(1, 6)]
        client = _Client([{"items": items, "missing": []}])
        env = _env(client)
        env.parity_docs.append(("sale_order", 1))
        self.assertTrue(parity.verdict(env, _auth).endswith("另有 2 处"))

    def test_kinds_and_chunks_are_separate_calls(self) -> None:
        empty = {"items": [], "missing": []}
        client = _Client([empty, empty, empty])
        env = _env(client)
        env.parity_docs.extend(("sale_invoice", i) for i in range(1, parity.MAX_IDS + 2))
        env.parity_docs.append(("dispatch", 900))
        self.assertEqual(parity.verdict(env, _auth), "")
        sent = [(call[1]["type"], len(call[1]["ids"])) for call in client.calls]
        self.assertEqual(sent, [("sale_invoice", parity.MAX_IDS), ("sale_invoice", 1), ("dispatch", 1)])

    def test_missing_route_skips_without_failing(self) -> None:
        client = _Client([U8CoError(404, "not_found", "没有这条路由")])
        env = _env(client)
        env.parity_docs.append(("dispatch", 7))
        with mock.patch.object(parity, "_warned", False), mock.patch("sys.stderr"):
            self.assertEqual(parity.verdict(env, _auth), "")
        self.assertEqual(env.parity_docs, [])

    def test_missing_doc_fails_with_parity_prefix(self) -> None:
        client = _Client([{"items": [], "missing": [42]}])
        env = _env(client)
        env.parity_docs.append(("sale_return", 42))
        text = parity.verdict(env, _auth)
        self.assertTrue(text.startswith("parity："))
        self.assertIn("退货单 42 缺失", text)

    def test_other_bridge_error_fails_the_case(self) -> None:
        client = _Client([U8CoError(500, "internal", "出错")])
        env = _env(client)
        env.parity_docs.append(("dispatch", 7))
        self.assertEqual(parity.verdict(env, _auth), "parity：核对没有完成（500 internal）")


class WalkHookTests(unittest.TestCase):
    def _walk(self, steps: int, replies: list, ids: list[int]) -> tuple[tuple[str, str], _Client]:
        client = _Client(replies)
        env = _env(client)
        spec = CaseSpec("c", "标题", steps=tuple(Step("custom") for _ in range(steps)))

        def run_step(_env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
            if ids:
                env.parity_docs.append(("sale_invoice", ids.pop(0)))
            return "PASS", ""

        with mock.patch.object(runner, "stopped", lambda _ctx: False), mock.patch.object(runner, "run_step", run_step), \
                mock.patch.object(runner, "auth_fields", _auth):
            return runner.walk(env, spec), client

    def test_violation_after_step_fails_the_case_at_that_step(self) -> None:
        dirty = {"items": [{"id": 4, "violations": [_BAD]}], "missing": []}
        (status, detail), client = self._walk(2, [dirty], [4])
        self.assertEqual(status, "FAIL")
        self.assertTrue(detail.startswith("步骤1 parity："))
        self.assertEqual(len(client.calls), 1)

    def test_clean_run_passes(self) -> None:
        clean = {"items": [{"id": 4, "violations": []}], "missing": []}
        (status, detail), _client = self._walk(2, [clean], [4])
        self.assertEqual((status, detail), ("PASS", "标题"))

    def test_env_for_starts_with_empty_pending_list(self) -> None:
        base = _env(_Client([]))
        base.parity_docs.append(("dispatch", 1))
        self.assertEqual(runner.env_for(base).parity_docs, [])
        self.assertEqual(base.parity_docs, [("dispatch", 1)])


class CustomStepParityTests(unittest.TestCase):
    def test_guard_checks_parity_before_cleanup_and_fails_on_violation(self) -> None:
        replies = [
            {"ok": True, "id": 88, "code": "TH01"},
            {"items": [{"id": 88, "code": "TH01", "violations": [_BAD]}], "missing": []},
            {"ok": True, "deleted": True},
        ]
        client = _Client(replies)
        operator = SimpleNamespace(acc="801", year="2026", code="op001", password="pw")
        env = Env(SimpleNamespace(), client, operator, "2026-12-14", "2026", "", {})  # type: ignore[arg-type]

        def body(run: stock_plus._Run) -> tuple[str, str]:
            doc = run.made(_GEN, {"type": "sale_return", "id": 1, "lines": []}, "生成退货单")
            run.drop("sale_return", doc)
            return "PASS", "ok"

        status, detail = stock_plus._guard(env, CaseSpec("sale-return-credit", "退货立账"), body)
        self.assertEqual(status, "FAIL")
        self.assertTrue(detail.startswith("parity："))
        self.assertEqual([call[0] for call in client.calls], [_GEN, parity.PARITY, "/v1/vouchers/delete"])
        self.assertEqual(client.calls[1][1]["type"], "sale_return")
        self.assertEqual(client.calls[1][1]["ids"], [88])


if __name__ == "__main__":
    unittest.main()
