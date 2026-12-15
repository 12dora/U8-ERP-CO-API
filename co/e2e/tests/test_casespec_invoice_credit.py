"""蓝字销售发票立账字段与应收审核（invoice_credit）的登记、SQL 形状与回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import invoice_credit as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.flow_pick_sql import invoice_src_body
from co.e2e.casespec.invoice_credit_sql import (
    ar_detail_sql,
    disp_credit_flag_sql,
    inv_credit_sql,
    invoice_credit_samples,
    pick_dispatch_credit_sql,
    pick_invoice_credit_sql,
    pick_no_plan_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_edit_sql import inv_src_sql
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_UPDATE = "/v1/vouchers/update"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: dict[str, list]) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers[route].pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


class _Sql:
    def __init__(self, answers: list[tuple[str, list[str]]]) -> None:
        # 款到发货分支（d）、多来源分支（e/f）账套里挑不到：放最前；d 的挑单语句含 _PICK_D，e/f 的挑单语句都读订单表。
        answers = [(_PICK_D, [""] * 4), ("dbo.SO_SOMain", [""] * 4), *answers]
        self.answers = [(key, list(rows)) for key, rows in answers]

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers:
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


def _env(client: object, today: str = "2026-12-14") -> SimpleNamespace:
    operator = SimpleNamespace(acc="802", year="2026", code="op001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today=today, bag={})


def _ok(**extra: object) -> dict:
    body: dict = {"ok": True}
    body.update(extra)
    return body


def _run(client: _Replay, sql: _Sql, today: str = "2026-12-14") -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return m.sale_invoice_credit(_env(client, today), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_tags_and_routes(self) -> None:
        (spec,) = m.invoice_credit_cases()
        self.assertEqual(spec.name, "sale-invoice-credit")
        self.assertEqual(known_names().count(spec.name), 1)
        self.assertTrue(spec.requires_login)
        self.assertEqual(spec.routes, (_GEN, _VERIFY, _UPDATE, _DELETE))
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("new:sale_invoice", spec.tags)
        self.assertIn("chain:sale", spec.tags)

    def test_invoice_pickers_do_not_filter_out_gathering_plan(self) -> None:
        self.assertNotIn("cGatheringPlan", invoice_src_body())
        self.assertNotIn("cGatheringPlan", inv_src_sql())

    def test_samples_pass_guard_and_reject_bad_inputs(self) -> None:
        rows = sample_sql()
        for name, query in invoice_credit_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
        self.assertIn("iLZYJ, -1) = 0", pick_dispatch_credit_sql("2026-12-14"))
        self.assertIn("iLZYJ, -1) = 1", pick_invoice_credit_sql())
        self.assertIn("cGatheringPlan", pick_no_plan_sql())
        for bad in (
            lambda: pick_dispatch_credit_sql("2026/12/14"),
            lambda: pick_dispatch_credit_sql("2026-12-14' OR 1=1--"),
            lambda: inv_credit_sql("0"),
            lambda: ar_detail_sql("1; DROP TABLE x"),
            lambda: disp_credit_flag_sql("abc"),
        ):
            with self.assertRaises(ValueError):
                bad()


_PICK_A = "ISNULL(a.iLZYJ, -1) = 0"
_PICK_B = "ISNULL(a.iLZYJ, -1) = 1"
_PICK_C = "LTRIM(RTRIM(ISNULL(d.cGatheringPlan, N''))) = N''"


_DOWNSTREAM = U8CoError(409, "state_mismatch", "单据已有下游单据")
_PICK_D = "ISNULL(a.iPLNum, 0) = 0 AND ISNULL(a.dblZQNum, 0) = 0"


def _link(inv: int, line: int, gone: bool = True) -> list[tuple[str, list[str]]]:
    """生单前读出库行；生单后读发票关联（删发票后发票不在则第二次读为空）与已开票数量（生单后 +1，删发票后回到 0）。"""
    return [
        ("FROM dbo.rdrecords32 AS r JOIN dbo.rdrecord32", [f"ROW:9{line}|8{line}|XS{line}|0.0000|5.0000\n"]),
        (f"b.SBVID = {inv} AND b.iDLsID = {line}", [f"ROW:9{line}|XS{line}|XS{line}|01|1.0000\n", "" if gone else "ROW:x\n"]),
        ("ISNULL(NULLIF(LTRIM(RTRIM(d.cBCode))", ["ROW:01\n"]),
        ("FROM dbo.rdrecord32 WHERE ID", ["ROW:1\n", "ROW:1\n"]),
        (f"WHERE AutoID = 9{line};", ["ROW:1.0000\n", "ROW:0.0000\n"]),
    ]


def _guards(count: int) -> dict[str, list]:
    """每张发票一次：桥拒绝删除、修改、复合修改已开票的出库单（409 有下游单据；删除走 delete，修改和复合修改各一次 update）。"""
    return {_UPDATE: [_DOWNSTREAM] * (2 * count)}


def _guards_with_edit(order: str) -> dict[str, list]:
    """order 里 g = 出库单守卫（409）、e = 改发票日期（200），按调用顺序。"""
    updates: list = []
    for ch in order:
        updates.extend([_DOWNSTREAM, _DOWNSTREAM] if ch == "g" else [_ok()])
    return {_UPDATE: updates}


def _branch_a(inv: int, disp: int, line: int, ar_credit: str = "0") -> list[tuple[str, list[str]]]:
    return [
        (_PICK_A, [f"ROW:{disp}|{line}|P01|2026-09-10|30|2026-10-10\n"]),
        (f"WHERE h.SBVID = {inv};", ["ROW:0|P01|2026-09-10|30|2026-10-10\n"]),
        (f"WHERE h.SBVID = {inv} AND d.cProcStyle", [f"ROW:1|2026-10-10|{ar_credit}\n", "ROW:0||0\n"]),
        (f"WHERE DLID = {disp};", ["ROW:1\n"]),
    ]


def _branch_b(inv: int, disp: int, line: int, ar_credit: str = "1") -> list[tuple[str, list[str]]]:
    return [
        (_PICK_B, [f"ROW:{disp}|{line}|P07|3|60\n"]),
        # 生单后（发票日期 = 今天 12-14），再把发票日期往前改到 12-11（本月内今天之前）：立账日、到期日跟着往前
        (f"WHERE h.SBVID = {inv};", ["ROW:1|P07|2026-12-17|60|2027-02-15\n", "ROW:1|P07|2026-12-14|60|2027-02-12\n"]),
        (f"WHERE h.SBVID = {inv} AND d.cProcStyle", [f"ROW:1|2027-02-12|{ar_credit}\n", "ROW:0||0\n"]),
        (f"WHERE DLID = {disp};", ["ROW:0\n"]),
    ]


def _branch_c(inv: int, disp: int, line: int) -> list[tuple[str, list[str]]]:
    return [
        (_PICK_C, [f"ROW:{disp}|{line}\n"]),
        (f"WHERE h.SBVID = {inv};", ["ROW:0||||\n"]),
        (f"WHERE h.SBVID = {inv} AND d.cProcStyle", ["ROW:1||0\n", "ROW:0||0\n"]),
        (f"WHERE DLID = {disp};", ["ROW:0\n"]),
    ]


class ReplayTests(unittest.TestCase):
    def test_pass_all_three_branches_and_tolerate_delete_409(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=501), _ok(id=502), _ok(id=503)],
            _VERIFY: [_ok() for _ in range(12)],
            _DELETE: [
                _DOWNSTREAM, _ok(deleted=True),
                _DOWNSTREAM, U8CoError(409, "state_mismatch", "已复核开票数量残留"),
                _DOWNSTREAM, _ok(deleted=True),
            ],
            **_guards_with_edit("ggeg"),
        })
        sql = _Sql(
            _branch_a(501, 11, 111) + _link(501, 111)
            + _branch_b(502, 12, 112) + _link(502, 112, gone=False)
            + _branch_c(503, 13, 113) + _link(503, 113)
        )
        status, note = _run(client, sql)
        self.assertEqual(status, "PASS", note)

    def test_missing_required_branch_fails_not_passes_silently(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=501)], _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_DOWNSTREAM, _ok(deleted=True)], **_guards(1),
        })
        sql = _Sql(_branch_a(501, 11, 111) + _link(501, 111) + [(_PICK_B, [""]), (_PICK_C, [""])])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL", note)
        self.assertIn("b 开票后", note)
        self.assertIn("未覆盖", note)

    def test_optional_no_plan_branch_is_marked_skipped(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=501), _ok(id=502)],
            _VERIFY: [_ok() for _ in range(8)],
            _DELETE: [_DOWNSTREAM, _ok(deleted=True), _DOWNSTREAM, _ok(deleted=True)],
            **_guards_with_edit("gge"),
        })
        sql = _Sql(_branch_a(501, 11, 111) + _link(501, 111) + _branch_b(502, 12, 112) + _link(502, 112) + [(_PICK_C, [""])])
        status, note = _run(client, sql)
        self.assertEqual(status, "PASS", note)
        self.assertIn("c 无协议：跳过", note)

    def test_fail_on_wrong_bcredit_still_deletes_invoice(self) -> None:
        client = _Replay({
            _GEN: [_ok(id=601)],
            _DELETE: [_ok(deleted=True)],
        })
        sql = _Sql([
            (_PICK_A, ["ROW:21|201|P01|2026-09-10|30|2026-10-10\n"]),
            ("WHERE h.SBVID = 601;", ["ROW:1|P01|2026-09-10|30|2026-10-10\n"]),
            *_link(601, 201),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("立账字段期望", note)
        self.assertEqual([route for route, _ in client.calls], [_GEN, _DELETE])

    def test_fail_on_double_credit_dispatch_and_invoice_both_billed(self) -> None:
        # 发货单 bCredit=1，发票应收明细也有 bCredit=1 行：旧桥的双重立账，立账次数 2，必须 FAIL，且清理走完。
        client = _Replay({
            _GEN: [_ok(id=701)],
            _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_DOWNSTREAM, _ok(deleted=True)],
            **_guards(1),
        })
        sql = _Sql([
            (_PICK_A, ["ROW:31|301|P01|2026-09-10|30|2026-10-10\n"]),
            ("WHERE h.SBVID = 701;", ["ROW:0|P01|2026-09-10|30|2026-10-10\n"]),
            ("WHERE h.SBVID = 701 AND d.cProcStyle", ["ROW:1|2026-10-10|1\n", "ROW:0||0\n"]),
            ("WHERE DLID = 31;", ["ROW:1\n"]),
            *_link(701, 301),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("立账次数应为 1，实际 2", note)
        actions = [fields["action"] for route, fields in client.calls if route == _VERIFY]
        self.assertEqual(actions, ["verify", "arap_verify", "arap_unverify", "unverify"])

    def test_fail_when_nobody_bills(self) -> None:
        # 发货单 bCredit=0 且发票应收明细没有 bCredit=1：有协议却没人立账，次数 0。
        client = _Replay({
            _GEN: [_ok(id=801)],
            _VERIFY: [_ok() for _ in range(4)],
            _DELETE: [_DOWNSTREAM, _ok(deleted=True)],
            **_guards_with_edit("ge"),
        })
        sql = _Sql([
            (_PICK_A, [""]),
            (_PICK_B, ["ROW:41|401|P07|3|60\n"]),
            ("WHERE h.SBVID = 801;", ["ROW:1|P07|2026-12-17|60|2027-02-15\n", "ROW:1|P07|2026-12-14|60|2027-02-12\n"]),
            ("WHERE h.SBVID = 801 AND d.cProcStyle", ["ROW:1|2027-02-12|0\n", "ROW:0||0\n"]),
            ("WHERE DLID = 41;", ["ROW:0\n"]),
            *_link(801, 401),
        ])
        status, note = _run(client, sql)
        self.assertEqual(status, "FAIL")
        self.assertIn("立账次数应为 1，实际 0", note)


class OutLinkTests(unittest.TestCase):
    """发票关联销售出库行：回读与期望不符、出库单没有被桥拒绝删改、删发票后已开票数量没回退，都必须 FAIL。"""

    def _one(self, link: list[tuple[str, list[str]]], delete: list, update: list) -> tuple[str, str]:
        client = _Replay({_GEN: [_ok(id=901)], _VERIFY: [_ok() for _ in range(4)], _DELETE: delete, _UPDATE: update})
        sql = _Sql([
            (_PICK_A, ["ROW:51|501|P01|2026-09-10|30|2026-10-10\n"]),
            ("WHERE h.SBVID = 901;", ["ROW:0|P01|2026-09-10|30|2026-10-10\n"]),
            ("WHERE h.SBVID = 901 AND d.cProcStyle", ["ROW:1|2026-10-10|0\n", "ROW:0||0\n"]),
            ("WHERE DLID = 51;", ["ROW:1\n"]),
            *link,
        ])
        return _run(client, sql)

    def test_unlinked_invoice_fails(self) -> None:
        link = _link(901, 501)
        link[1] = (link[1][0], ["ROW:|||01|1.0000\n"])
        status, note = self._one(link, [_ok(deleted=True)], [])
        self.assertEqual(status, "FAIL")
        self.assertIn("isaleoutid", note)

    def test_wrong_bank_fails(self) -> None:
        link = _link(901, 501)
        link[2] = (link[2][0], ["ROW:04\n"])
        status, note = self._one(link, [_ok(deleted=True)], [])
        self.assertEqual(status, "FAIL")
        self.assertIn("cBCode", note)

    def test_settled_quantity_not_recorded_fails(self) -> None:
        link = _link(901, 501)
        link[4] = (link[4][0], ["ROW:0.0000\n"])
        status, note = self._one(link, [_ok(deleted=True)], [])
        self.assertEqual(status, "FAIL")
        self.assertIn("已开票数量应为 1.0000", note)

    def test_out_delete_not_refused_fails(self) -> None:
        status, note = self._one(_link(901, 501), [_ok(deleted=True), _ok(deleted=True)], [])
        self.assertEqual(status, "FAIL")
        self.assertIn("删除应 409", note)

    def test_out_update_not_refused_fails(self) -> None:
        status, note = self._one(_link(901, 501), [_DOWNSTREAM, _ok(deleted=True)], [_ok()])
        self.assertEqual(status, "FAIL")
        self.assertIn("修改应 409", note)

    def test_refused_for_an_unrelated_reason_fails(self) -> None:
        # 409 但既不是「有下游单据」，也不是先于它的已审核 / 跨月拒绝：不能算守卫生效。
        other = U8CoError(409, "state_mismatch", "单据已关闭")
        status, note = self._one(_link(901, 501), [other, _ok(deleted=True)], [])
        self.assertEqual(status, "FAIL")
        self.assertIn("单据已有下游单据", note)

    def test_settled_not_restored_after_delete_fails(self) -> None:
        link = _link(901, 501)
        link[4] = (link[4][0], ["ROW:1.0000\n", "ROW:1.0000\n"])
        status, note = self._one(link, [_DOWNSTREAM, _ok(deleted=True)], [_DOWNSTREAM, _DOWNSTREAM])
        self.assertEqual(status, "FAIL")
        self.assertIn("应回到 0.0000", note)

    def test_joint_update_not_refused_fails(self) -> None:
        status, note = self._one(_link(901, 501), [_DOWNSTREAM, _ok(deleted=True)], [_DOWNSTREAM, _ok()])
        self.assertEqual(status, "FAIL")
        self.assertIn("复合修改", note)

    def test_joint_update_changing_verify_state_fails(self) -> None:
        link = _link(901, 501)
        link[3] = (link[3][0], ["ROW:1\n", "ROW:0\n"])
        status, note = self._one(link, [_DOWNSTREAM, _ok(deleted=True)], [_DOWNSTREAM, _DOWNSTREAM])
        self.assertEqual(status, "FAIL")
        self.assertIn("审核状态变了", note)


if __name__ == "__main__":
    unittest.main()
