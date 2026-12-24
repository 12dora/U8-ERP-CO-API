"""销售出库生单指定单号、code_to_head 的用例（compose_sale_out_code）：登记、SQL 和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import compose_sale_out_code as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.compose_sale_out_code_sql import BODY, compose_sale_out_code_samples, head_fields_sql
from co.e2e.casespec.coverage import select_changed
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.compose_registry import COMPOSE_ROUTE, FAIL_CODE, FAIL_PATH
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("compose-sale-out-recode", "compose-sale-out-recode-neg", "compose-sale-out-recode-refuse", "compose-sale-out-code-to-head")
_SPEC = CaseSpec("t", "t", (), (Step("custom"),), True)
_OLD, _NEW = 5, 6
_CODE = "DEMO-0007"
_HEAD_COLS = {
    "ccode": "nvarchar|30|0", "ddate": "datetime|0|3", "cmemo": "nvarchar|255|0", "csysbarcode": "nvarchar|80|0",
    "cdefine1": "nvarchar|20|0", "cdefine4": "datetime|0|3", "cdefine5": "int|0|0",
}
_EXTRA_COLS = {"chdefine1": "nvarchar|20|0", "chdefine2": "decimal|0|2", "chdefine3": "nvarchar|4|0", "chdefine9": "nvarchar|60|0"}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _rows(*values: str) -> str:
    return "".join(f"ROW:{value}\n" for value in values)


def _refusal(code: str, step: int, message: str = "拒绝") -> tuple[int, dict]:
    return 409, {"ok": False, "code": code, "message": message, "step": step, "rolled_back": True}


class _Bridge:
    """模拟桥与账套：发货行 21 上最多一张出库单（out）。tweak 改写成功后的表头，leak 表示失败的组合改动了旧单。"""

    def __init__(self, binned: bool = False, rule: str = "0|1", tweak: dict | None = None, leak: bool = False) -> None:
        self.binned, self.rule, self.tweak, self.leak = binned, rule, tweak or {}, leak
        self.out = 0
        self.head: dict[str, str] = {}
        self.composed: list[list[dict]] = []
        self.calls: list[tuple[str, str]] = []
        self.keys: dict[str, dict] = {}

    # ---- 桥 ----

    def _fill(self, out: int, body: dict) -> None:
        code = body.get("head", {}).get("ccode", _CODE)
        self.out = out
        self.head = {"ddate": "2026-12-14", **body.get("head", {}), "ccode": code, "csysbarcode": f"||st32|{code}"}
        self.head.update({name: code for name in body.get("code_to_head", [])})

    def call_raw(self, route: str, fields: dict) -> tuple[int, dict]:
        assert route == COMPOSE_ROUTE and fields["dry_run"] is False
        steps = fields["steps"]
        self.composed.append(steps)
        if len(steps) == 2:
            self.out = 0
            return 200, {"ok": True, "steps": [{"result": {"id": self.out}}, {"result": {"deleted": True}}]}
        body = steps[2]["body"]
        refused = self._refused(steps, body)
        if refused is not None:
            if self.leak:
                self.head["cdefine1"] = "别的值"
            return refused
        self._fill(_NEW, body)
        self.head.update(self.tweak)
        return 200, {"ok": True, "steps": [{}, {}, {"result": {"id": _NEW, "code": self.head["ccode"]}}, {}]}

    def _refused(self, steps: list[dict], body: dict) -> tuple[int, dict] | None:
        code = body.get("head", {}).get("ccode")
        if code and self.rule == "0|0":
            return _refusal("code_auto_only", 2)
        if code not in (None, _CODE):
            return _refusal("code_taken" if code == "OTHER-1" else "code_unissued", 2)
        if self.binned:
            return _refusal("u8_rejected", 3, "没有货位")
        return _refusal(FAIL_CODE, 4) if steps[-1]["path"] == FAIL_PATH else None

    def call(self, route: str, fields: dict) -> dict:
        action, kind = route.rsplit("/", 1)[1], fields["type"]
        self.calls.append((fields.get("action", action), kind))
        if kind != "sale_out":
            return {"ok": True, "id": {"sale_order": 1, "dispatch": 2}[kind]}
        if action == "delete":
            self.out = 0
        if action != "generate":
            return {"ok": True, "id": fields["id"]}
        if fields.get("dry_run"):
            head = dict.fromkeys(fields["code_to_head"], "DEMO-0006")
            return {"ok": True, "dry_run": True, "docs": [{"type": "sale_out", "code": "DEMO-0006", "head": head}]}
        self._fill(_OLD, fields)
        self.head.update(self.tweak if fields.get("code_to_head") else {})
        return {"ok": True, "id": _OLD, "code": _CODE}

    # ---- 账套 ----

    def sql(self, _env: object, query: str, _label: str) -> str:
        for key, answer in self._fields() + self._answers():
            if key in query:
                return answer
        raise AssertionError("没有准备回答：" + query[:160])

    def _fields(self) -> list[tuple[str, str]]:
        def cols(found: dict[str, str]) -> str:
            return _rows(*(f"{name}|{spec}" for name, spec in found.items()))

        body = {"iquantity": "decimal|0|6", "cbsysbarcode": "nvarchar|80|0"}
        code = self.head.get("ccode", "")
        head = [f"{name}={self.head.get(name, '')}" for name in (*_HEAD_COLS, *_EXTRA_COLS)]
        return [
            ("OBJECT_ID(N'dbo.rdrecord32',", cols(_HEAD_COLS)),
            ("OBJECT_ID(N'dbo.rdrecord32_extradefine',", cols(_EXTRA_COLS)),
            ("OBJECT_ID(N'dbo.rdrecords32',", cols(body)),
            ("FROM dbo.rdrecord32 AS h LEFT JOIN dbo.rdrecord32_extradefine", _rows(*head)),
            ("FROM dbo.rdrecords32 AS b\nCROSS APPLY", _rows("51.iquantity=1.000000", f"51.cbsysbarcode=||st32|{code}|1")),
            ("CONVERT(bigint, h.ufts)", _rows(f"1.0000|2.0000|1.0000|2.0000|操作员甲|{self.head.get('ddate')}|77|78|2026-12-14")),
            ("dbo.VoucherNumber", _rows(self.rule)),
            ("h.ID <> ", _rows("OTHER-1")),
        ]

    def _answers(self) -> list[tuple[str, str]]:
        moved = 1 if self.out else 0
        lines = [f"21|11|W1|2.0000|{moved}.0000"] + ([] if self.binned else ["22|12|W1|1.0000|0.0000"])
        return [
            ("CROSS APPLY (SELECT TOP (1) s.cPosCode", _rows("C1|ST|D1|P1|I1|W1|A1|5.0000|") if self.binned else ""),
            ("JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock", _rows("C1|ST|D1|P1|I1|W1")),
            ("SELECT DISTINCT b.ID", _rows(str(self.out)) if self.out else ""),
            ("cHandler", _rows("操作员甲|2026-12-14 00:00:00")),
            (f"rdrecords32 AS b WHERE b.ID = {self.out or 0}", _rows("21|1.0000|W1|0")),
            ("InvPositionSum AS p", _rows(f"{5 - moved}.0000")),
            ("CurrentStock AS c", _rows(f"{9 - moved}.0000")),
            ("CONVERT(varchar(20), x.iDLsID) + N'|'", _rows(*lines)),
            ("DispatchLists", _rows("21")),
            ("SO_SODetails", _rows("11") if self.binned else _rows("11", "12")),
        ]


def _run(op, bridge: _Bridge) -> tuple[str, str]:
    env = SimpleNamespace(
        ctx=SimpleNamespace(), client=bridge, operator=SimpleNamespace(acc="801", year="2026", code="op001", password="pw"),
        operator_name="操作员甲", year="2026", today="2026-12-14", bag={},
    )
    with mock.patch.object(sp, "run_guarded", bridge.sql):
        return op(env, _SPEC, _SPEC.steps[0])


class RegistryTests(unittest.TestCase):
    def test_registered_with_ops_and_coverage(self) -> None:
        names = known_names()
        cases = m.compose_sale_out_code_cases()
        self.assertEqual(tuple(spec.name for spec in cases), _NAMES)
        for spec in cases:
            self.assertEqual(names.count(spec.name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
            self.assertIn(COMPOSE_ROUTE, spec.routes)
            self.assertIn(spec.name, select_changed(["co/bridge/src/StockGenSaleCode.cs"], list(names)))

    def test_sql_passes_guard_and_takes_listed_columns_only(self) -> None:
        for name, query in compose_sale_out_code_samples():
            self.assertEqual(sql_block_reason(query), "", name)
        self.assertIn(BODY, dict(compose_sale_out_code_samples())["soc-body"])
        with self.assertRaises(ValueError):
            head_fields_sql("101", [("cwhname", "nvarchar")], [])


class RecodeTests(unittest.TestCase):
    def test_one_transaction_keeps_the_number_and_writes_every_field(self) -> None:
        bridge = _Bridge()
        status, detail = _run(m.compose_sale_out_recode, bridge)
        self.assertEqual(status, "PASS", detail)
        steps = bridge.composed[0]
        self.assertEqual([step["path"] for step in steps],
                         ["vouchers/verify", "vouchers/delete", "vouchers/generate", "vouchers/verify"])
        body = steps[2]["body"]
        self.assertEqual(body["head"]["ccode"], _CODE)
        self.assertEqual(body["head"]["ddate"], "2026-12-15")
        self.assertEqual(body["head"]["cdefine4"], "2026-12-14")
        self.assertEqual((body["head"]["cdefine5"], body["head"]["chdefine2"]), ("12", "12.5"))
        # 放得下单号的文本列：chdefine1、chdefine9（chdefine3 只有 4 个字符，留给普通字段）。
        self.assertEqual(body["code_to_head"], ["chdefine1", "chdefine9"])
        self.assertEqual(body["head"]["chdefine3"], "DEMO")
        self.assertEqual(steps[3]["body"]["id"], {"$ref": "rd.id"})
        self.assertEqual(bridge.out, 0)
        self.assertNotIn(("delete", "sale_out"), bridge.calls)

    def test_wrong_number_define_date_or_bar_code_fails_and_cleans_up(self) -> None:
        for tweak in ({"ccode": "DEMO-0008"}, {"chdefine9": "DEMO-0008"}, {"ddate": "2026-12-14"}, {"csysbarcode": "||st32|DEMO-0008"},
                      {"cdefine5": "13"}):
            bridge = _Bridge(tweak=tweak)
            status, _detail = _run(m.compose_sale_out_recode, bridge)
            self.assertEqual(status, "FAIL", tweak)
            self.assertIn(("delete", "sale_out"), bridge.calls)

    def test_automatic_numbering_is_refused(self) -> None:
        status, detail = _run(m.compose_sale_out_recode, _Bridge(rule="0|0"))
        self.assertEqual(status, "PASS", detail)
        self.assertIn("code_auto_only", detail)


class RolledBackTests(unittest.TestCase):
    def test_verify_refused_leaves_the_old_document(self) -> None:
        bridge = _Bridge(binned=True)
        status, detail = _run(m.compose_sale_out_recode_neg, bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertIn("没有货位", detail)
        self.assertNotIn("cposition", bridge.composed[0][2]["body"]["lines"][0])
        self.assertEqual(len(bridge.composed[0]), 4)

    def test_without_a_bin_warehouse_a_failing_step_follows(self) -> None:
        bridge = _Bridge()
        status, detail = _run(m.compose_sale_out_recode_neg, bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(bridge.composed[0][-1]["path"], FAIL_PATH)
        self.assertIn("未测审核被拒", detail)

    def test_changed_field_after_rollback_fails(self) -> None:
        for binned in (True, False):
            status, detail = _run(m.compose_sale_out_recode_neg, _Bridge(binned=binned, leak=True))
            self.assertEqual(status, "FAIL")
            self.assertIn("head.cdefine1", detail)

    def test_taken_and_unissued_numbers(self) -> None:
        bridge = _Bridge()
        status, detail = _run(m.compose_sale_out_recode_refuse, bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([steps[2]["body"]["head"]["ccode"] for steps in bridge.composed], ["OTHER-1", "DEMO-9999"])


class CodeToHeadTests(unittest.TestCase):
    def test_generated_number_is_copied(self) -> None:
        bridge = _Bridge()
        status, detail = _run(m.compose_sale_out_code_to_head, bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(bridge.composed, [])
        self.assertEqual(bridge.calls.count(("generate", "sale_out")), 3)

    def test_other_value_fails(self) -> None:
        status, _detail = _run(m.compose_sale_out_code_to_head, _Bridge(tweak={"chdefine9": "DEMO-0008"}))
        self.assertEqual(status, "FAIL")


if __name__ == "__main__":
    unittest.main()
