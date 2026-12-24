"""蓝字销售发票指定汇率 iexchrate（invoice_rate）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.client.u8co_client import U8CoError

from co.e2e.casespec import invoice_rate as m
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.invoice_rate_sql import head_sql, invoice_rate_samples, lines_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.test_casespec_invoice_sum import _env, _ok, _Replay, _Sql

_GEN = "/v1/vouchers/generate"
# 数量 2、含税单价 100、税率 13%：无税 176.99 + 税 23.01 = 200。
_NATIVE = "2.000000|100.000000|88.495575|176.990000|23.010000|200.000000"
_FX = "外币A"
_AT_A = f"ROW:{_NATIVE}|628.318583|1256.630000|163.370000|1420.000000\n"
_AT_B = f"ROW:{_NATIVE}|631.477876|1262.950000|164.190000|1427.140000\n"
# 价税合计 200.6：无税 177.52 + 税 23.08。
_SUM_B = "ROW:2.000000|100.300000|88.761062|177.520000|23.080000|200.600000|633.372310|1266.730000|164.690000|1431.420000\n"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _client() -> _Replay:
    refused = U8CoError(400, "bad_request", "汇率必须大于 0")
    gens = [_ok(id=2), refused, _ok(id=7), _ok(dry_run=True), _ok(id=8), _ok(id=9)]
    return _Replay({
        "/v1/vouchers/create": [_ok(id=1)],
        "/v1/vouchers/verify": [_ok() for _ in range(4)],
        _GEN: gens,
        "/v1/vouchers/delete": [_ok(deleted=True) for _ in range(5)],
    })


def _sql(lines: tuple[str, str, str] = (_AT_A, _AT_B, _SUM_B), rate: str = "7.135700") -> _Sql:
    return _Sql([
        ("AS v\nFROM dbo.Warehouse AS w", ["ROW:C1|ST|D1|P1|I1|W1\n"]),
        ("MIN(d.iSOsID)", ["ROW:31\n"]),
        ("MIN(x.iDLsID)", ["ROW:41\n"]),
        ("FROM dbo.DispatchList AS h", [f"ROW:{_FX}|7.100000\n"]),
        ("ISNULL(h.cexch_name, N'')", [f"ROW:{_FX}|7.100000\n", f"ROW:{_FX}|{rate}\n", f"ROW:{_FX}|{rate}\n"]),
        ("d.iSettleQuantity", ["ROW:0.0000\n"] * 4),
        ("WHERE b.iDLsID = 41", ["ROW:0\n"] * 4),
        ("b.iNatUnitPrice", list(lines)),
        ("FROM dbo.SaleBillVouch AS h WHERE h.SBVID", ["ROW:0\n"] * 3),
    ])


def _run(client: _Replay, sql: _Sql, currency: str = _FX) -> tuple[str, str]:
    env = _env(client)
    env.bag["fx_currency"] = currency
    with mock.patch.object(sp, "run_guarded", sql):
        return m.sale_invoice_rate(env, CaseSpec("s", "s"), Step("custom"))


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_and_routes(self) -> None:
        (spec,) = m.invoice_rate_cases()
        self.assertEqual(known_names().count("sale-invoice-rate"), 1)
        self.assertEqual(spec.name, "sale-invoice-rate")
        self.assertIn(_GEN, spec.routes)
        self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))
        self.assertIn("w:sale_invoice", spec.tags)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in invoice_rate_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        for call in (lambda: lines_sql("1 OR 1=1"), lambda: head_sql("SO_SOMain", "ID", "1")):
            with self.assertRaises(ValueError):
                call()


class ReplayTests(unittest.TestCase):
    def test_pass_with_and_without_sum(self) -> None:
        client = _client()
        status, note = _run(client, _sql())
        self.assertEqual(status, "PASS", note)
        order = client.calls[0][1]
        self.assertEqual((order["head"]["cexch_name"], order["head"]["iExchRate"]), (_FX, 7.1))
        self.assertEqual(order["lines"][0]["iTaxUnitPrice"], 100)
        gens = [fields for route, fields in client.calls if route == _GEN][1:]
        self.assertEqual([one.get("head") for one in gens], [
            {"iexchrate": 0}, None, {"iexchrate": 7.1357}, {"iexchrate": 7.1357}, {"iexchrate": 7.1357}])
        self.assertIs(gens[2]["dry_run"], True)
        self.assertEqual(gens[4]["lines"], [{"source_line_id": 41, "quantity": 2, "isum": 200.6}])

    def test_no_foreign_currency(self) -> None:
        status, _note = _run(_client(), _sql(), currency="")
        self.assertEqual(status, "N/A")

    def test_fail_when_local_amounts_keep_the_old_rate(self) -> None:
        status, note = _run(_client(), _sql(lines=(_AT_A, _AT_A, _SUM_B)))
        self.assertEqual(status, "FAIL")
        self.assertIn("本币无税金额", note)

    def test_fail_when_head_keeps_the_old_rate(self) -> None:
        status, note = _run(_client(), _sql(rate="7.100000"))
        self.assertEqual(status, "FAIL")
        self.assertIn("汇率 7.1357", note)

    def test_fail_when_native_amounts_move(self) -> None:
        moved = _AT_B.replace("100.000000", "100.000001", 1)
        status, note = _run(_client(), _sql(lines=(_AT_A, moved, _SUM_B)))
        self.assertEqual(status, "FAIL")
        self.assertIn("原币各列应不变", note)


if __name__ == "__main__":
    unittest.main()
