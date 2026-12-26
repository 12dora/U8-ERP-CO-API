"""写入前功能权限检查的用例（perm_write_gate）：登记、拒绝的核对、适用条件。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import perm_write_gate as gate
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable

_TEXT = "没有生产订单审核（MO02001RLS）或生产订单审核（MO03001RLS）权限"


class FakeRun:
    env = None

    def __init__(self, status: int = 404) -> None:
        self.status = status

    def send(self, _route: str, extra: dict) -> tuple[int, dict]:
        assert extra["dry_run"] is True
        return self.status, {"code": "not_found"}


def _bridge(on: bool, functions: tuple[str, ...] = (), skip: str = ""):
    def call(_env, _op, route: str, extra: dict) -> tuple[int, dict]:
        if route == "/v1/perm/snapshot":
            return 200, {"supervisor": False, "functions": list(functions)}
        assert extra["dry_run"] is True
        body = extra["steps"][0]["body"] if "steps" in extra else extra
        if not on or body["type"] == skip:
            return 404, {"code": "not_found", "message": "单据不存在"}
        codes = "或".join(f"审核（{code}）" for code in gate._NEEDS[body["type"]])
        return 403, {"code": "no_permission", "message": f"没有{codes}权限"}

    return mock.patch.object(gate, "call_as", call)


class PermWriteGateTests(unittest.TestCase):
    def setUp(self) -> None:
        patcher = mock.patch.object(gate, "perm_operator", lambda _env: object())
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_registered(self) -> None:
        self.assertIn("perm-write-gate", known_names())
        self.assertIn("perm_write_gate", ops_run._ops())

    def test_refusal(self) -> None:
        needs = ("MO02001RLS", "MO03001RLS")
        self.assertEqual(gate.refusal(403, "no_permission", _TEXT, needs), "")
        self.assertTrue(gate.refusal(403, "no_permission", "没有该单据的数据权限", needs))
        self.assertTrue(gate.refusal(409, "u8_rejected", _TEXT, needs))

    def test_pass_and_failures(self) -> None:
        with _bridge(True):
            self.assertEqual(gate._gate_body(FakeRun())[0], "PASS")
            with self.assertRaises(_Fail):
                gate._gate_body(FakeRun(403))
        with _bridge(True, skip="ar_receipt"), self.assertRaises(_Fail):
            gate._gate_body(FakeRun())

    def test_not_applicable(self) -> None:
        for on, functions in ((False, ()), (True, ("SA03010103",))):
            with _bridge(on, functions), self.assertRaises(_NotApplicable):
                gate._gate_body(FakeRun())


if __name__ == "__main__":
    unittest.main()
