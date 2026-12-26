"""采购发票多来源、参照订单、无来源新增与到货单自定义项用例（pu_invoice_more）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import ops_run
from co.e2e.casespec import pu_invoice_more as pm
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_invoice_more_sql import pu_invoice_more_samples
from co.e2e.casespec.samples import sample_sql
from co.e2e.casespec.tags import auto_tags
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_REFUSED = (409, {"ok": False, "code": "state_mismatch", "message": "账套设置了普通业务必有订单（PU.bPTHavePO），不能无来源录入采购发票"})


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    """无来源新增一例的回放：选项开关、蓝字的回答；发票的红蓝和行数按最近一次新建的请求回答。"""

    def __init__(self, blue: tuple[int, dict]) -> None:
        self.option = "True"
        self.blue = blue
        self.red = False
        self.made: list[bool] = []
        self.started = "2024-01-01"

    def call(self, route: str, fields: dict) -> tuple[int, dict]:
        if route.endswith("/load"):
            return 404, {"ok": False, "code": "not_found"}
        if not route.endswith("/create"):
            return 200, {"ok": True}
        self.red = fields["head"].get("red") is True
        if self.option == "True" and not self.red:
            return self.blue
        self.made.append(self.red)
        return 200, {"ok": True, "id": 700 + len(self.made)}

    def sql(self, query: str) -> str:
        if "UPDATE dbo.AccInformation" in query:
            self.option = "True" if "N'True'" in query else "False"
            return "ROW:1\n"
        if "ISNULL(o.cValue" in query:
            return f"ROW:{self.option}\n"
        if "FROM dbo.Warehouse AS w" in query:
            return "ROW:01|V01|D01|INV-1|01\n"
        if "dPUStartDate" in query:
            return f"ROW:{self.started}\n"
        if "bPTHavePO" in query:
            return "ROW:1\n" if self.option == "True" else "ROW:0\n"
        if "dbo.PurBillVouch AS h" in query:
            return "ROW:1|1|-2.0000|0.0000|0||\n" if self.red else "ROW:0|1|2.0000|0.0000|0||\n"
        raise AssertionError("没有准备回答：" + query[:80])


def _free(client: _Replay, run=pm.pu_invoice_free) -> tuple[str, str]:
    operator = SimpleNamespace(acc="802", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=object(), operator=operator, year="2026", today="2026-10-03", bag={"fx_currency": "美元"})

    def invoke(_client: object, route: str, fields: dict) -> tuple[int, dict]:
        return client.call(route, fields)

    def sql(_env: object, query: str, _label: str) -> str:
        return client.sql(query)

    with mock.patch.object(sp, "run_guarded", sql), mock.patch.object(sp, "invoke", invoke):
        return run(env, _SPEC, _STEP)  # type: ignore[arg-type]


class RegistrationTests(unittest.TestCase):
    def test_registered_once(self) -> None:
        for spec in pm.pu_invoice_more_cases():
            with self.subTest(case=spec.name):
                self.assertEqual(known_names().count(spec.name), 1)
                self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
                self.assertTrue(spec.optional and spec.routes and auto_tags(spec) >= spec.tags)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in pu_invoice_more_samples():
            with self.subTest(name=name):
                self.assertIn((name, query), rows)
                self.assertFalse(sql_block_reason(query))


class FreeInvoiceTests(unittest.TestCase):
    def test_option_refuses_blue_only(self) -> None:
        client = _Replay(_REFUSED)
        verdict, note = _free(client)
        self.assertEqual(verdict, "PASS", note)
        self.assertEqual(client.made, [True, False, False])  # 红字；选项临时关闭后蓝字本币、外币
        self.assertEqual(client.option, "True")

    def test_not_started_expects_refusal(self) -> None:
        refused = (409, {"ok": False, "code": "state_mismatch", "message": "账套未启用采购管理"})
        client = _Replay(refused)
        client.started = ""
        client.call = lambda route, fields: refused  # type: ignore[method-assign]
        verdict, note = _free(client, pm.pu_invoice_not_started)
        self.assertEqual(verdict, "PASS", note)
        # 生命周期一例在这种账套上什么也没做，不能记 PASS。
        self.assertEqual(_free(client)[0], "N/A")

    def test_started_account_skips_refusal_case(self) -> None:
        self.assertEqual(_free(_Replay(_REFUSED), pm.pu_invoice_not_started)[0], "N/A")

    def test_blue_accepted_under_the_option_fails(self) -> None:
        verdict, note = _free(_Replay((200, {"ok": True, "id": 900})))
        self.assertEqual(verdict, "FAIL")
        self.assertIn("必有订单打开时蓝字应 409", note)


if __name__ == "__main__":
    unittest.main()
