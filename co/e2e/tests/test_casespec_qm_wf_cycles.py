"""来料检验单、不良品处理单审批一轮（qm_wf_cycles）的登记、SQL 和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import ops_run, runner
from co.e2e.casespec import qm_reject, qm_wf_cycles as m
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("wf-qm03-cycle", "wf-qm05-cycle", "wf-qm06-cycle")
_CLEAN = "0|0|||||||0|0.0000"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Flow:
    """假审批流：nodes 个环节；同意逐环节推进，弃审退回末环节，不同意在末环节结束。sticky：撤销后仍显示审批中。"""

    def __init__(self, nodes: int = 1, ready: str = "1|1", sticky: bool = False, refuses: str = "") -> None:
        self.nodes, self.ready, self.sticky, self.refuses = nodes, ready, sticky, refuses
        self.status, self.node, self.doc = "not_submitted", 0, 0
        self.history: list[int] = []
        self.calls: list[str] = []

    def call(self, route: str, fields: dict) -> dict:
        action = route.rsplit("/", 1)[1]
        self.calls.append(action)
        if action == "generate":
            self.doc = 71
            return {"ok": True, "id": 71}
        if action == "delete":
            if self.status != "not_submitted":
                raise U8CoError(409, "state_mismatch", "已提交审批")
            self.doc = 0
            return {"ok": True, "deleted": True}
        if action == "history":
            return {"ok": True, "history": [{"action": number} for number in self.history]}
        getattr(self, "_" + action)()
        return {"ok": True, "wf": {"status": self.status, "verifier": "张三" if self.status == "approved" else ""}}

    def _submit(self) -> None:
        if self.status == "in_approval":
            raise U8CoError(409, "already_submitted", "单据已提交")
        self.status, self.node = "in_approval", 0
        self.history.append(0)

    def _approve(self) -> None:
        self._step(1, "approved")

    def _disagree(self) -> None:
        if self.refuses:
            raise U8CoError(409, "u8_rejected", self.refuses)
        self._step(2, "not_approved")

    def _step(self, action: int, final: str) -> None:
        self.history.append(action)
        self.node += 1
        self.status = final if self.node >= self.nodes else "in_approval"

    def _abandon(self) -> None:
        self.history.append(7)
        self.status, self.node = "in_approval", self.nodes - 1

    def _withdraw(self) -> None:
        self.status = "in_approval" if self.sticky else "not_submitted"

    def _verify(self) -> None:
        raise U8CoError(409, "workflow_enabled", "受审批流控制")

    def sql(self, _env: object, query: str, _label: str) -> str:
        if "Table_WorkFlowRelease" in query:
            return f"ROW:{self.ready}\n" if self.ready else ""
        if "UPDATE dbo.Table_Task" in query:
            return "ROW:1\n"
        if "OUTER APPLY" in query and "QMREJECTVOUCHERS" in query:
            return f"ROW:{_CLEAN}\n" if not self.doc else "ROW:1|1|71|QMDOC1|355|QM05||1|1|1.0000\n"
        raise AssertionError("没有准备回答：" + query[:120])


def _env(flow: _Flow) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="x")
    return SimpleNamespace(client=flow, operator=operator, year="2026", today="2026-12-24", operator_name="张三", bag={"qmi_qm03": "61"}, focus="")


def _reject(flow: _Flow, op: str = "wf_qm05_cycle") -> tuple[str, str]:
    picked = qm_reject.Pick(31, 1, "I0001", "01", "Sys01")
    with mock.patch.object(m, "run_guarded", flow.sql), mock.patch.object(qm_reject, "run_guarded", flow.sql), \
            mock.patch.object(m, "pick", return_value=(picked, "")):
        return m.QM_WF_CYCLE_OPS[op](_env(flow), CaseSpec("t", "t"), Step("custom"))


class RegistryTests(unittest.TestCase):
    def test_registered_with_ops_tags_and_coverage(self) -> None:
        names = known_names()
        specs = m.qm_wf_cycle_cases()
        self.assertEqual(tuple(spec.name for spec in specs), _NAMES)
        for spec in specs:
            self.assertEqual(names.count(spec.name), 1)
            self.assertTrue(spec.optional)
            self.assertIn("wf", auto_tags(spec))
            self.assertTrue(all(ops_run.has_op(step.sql_name) for step in spec.steps if step.kind == "custom"))
            self.assertIn(spec.name, select_changed(["co/bridge/src/WfProxy.cs"], list(names)))
        self.assertEqual(specs[0].steps[0].sql_name, "qm_wf_ready")
        self.assertIn("wf-qm03-cycle", runner._CLEANUP)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in m.qm_wf_cycle_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        for bad in (lambda: m.flow_ready_sql("SA01", "op001"), lambda: m.flow_ready_sql("QM05", "x'"), lambda: m.reassign_sql("SA01", "1", "op001")):
            with self.assertRaises(ValueError):
                bad()


class RoundTests(unittest.TestCase):
    def test_agree_and_disagree_run_with_one_or_more_nodes(self) -> None:
        for nodes in (1, 3):
            flow = _Flow(nodes)
            status, detail = _reject(flow)
            self.assertEqual(status, "PASS", detail)
            self.assertEqual((flow.calls.count("approve"), flow.calls.count("disagree")), (nodes, 1))
            self.assertEqual(flow.calls[-3:], ["abandon", "withdraw", "delete"])
            self.assertEqual((flow.status, flow.doc), ("not_submitted", 0))

    def test_product_reject_expects_u8_to_refuse_disagree(self) -> None:
        flow = _Flow(2, refuses="更新审核标志失败！")
        status, detail = _reject(flow, "wf_qm06_cycle")
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(flow.calls[-4:], ["disagree", "history", "withdraw", "delete"])
        self.assertEqual((flow.history, flow.status, flow.doc), ([0, 1, 1, 7], "not_submitted", 0))
        for other in (_Flow(), _Flow(refuses="没有权限")):
            status, detail = _reject(other, "wf_qm06_cycle")
            self.assertEqual((status, other.doc), ("FAIL", 0))
            self.assertIn("应由 U8 拒绝", detail)

    def test_incoming_check_round_uses_the_made_document(self) -> None:
        flow = _Flow(2)
        spec = m.qm_wf_cycle_cases()[0]
        step = next(step for step in spec.steps if step.sql_name == "qm_wf_round")
        with mock.patch.object(m, "run_guarded", flow.sql):
            status, detail = m.wf_round(_env(flow), spec, step)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("QM03 61", detail)

    def test_no_flow_or_person_stops_before_the_first_write(self) -> None:
        for ready, needle in (("0|1", "没有发布"), ("", "没有发布"), ("1|0", "没有关联人员")):
            flow = _Flow(ready=ready)
            status, detail = _reject(flow)
            self.assertEqual((status, flow.calls), ("N/A", []))
            self.assertIn(needle, detail)

    def test_failed_round_withdraws_and_cleans_up(self) -> None:
        flow = _Flow(sticky=True)
        status, detail = _reject(flow)
        self.assertEqual(status, "FAIL")
        self.assertIn("withdraw", detail)
        self.assertEqual(flow.calls[-3:], ["withdraw", "verify", "delete"])


if __name__ == "__main__":
    unittest.main()
