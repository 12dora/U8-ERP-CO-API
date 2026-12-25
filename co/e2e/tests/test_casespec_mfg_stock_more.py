"""产成品入库无来源、修改时加来源行、补料（mfg_stock_more）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import mfg_stock_more as more
from co.e2e.casespec import mo_made, ops_run
from co.e2e.casespec import mfg_sources as mfg
from co.e2e.casespec import mfg_sources_sql as sql
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support
from co.e2e.tests.test_casespec_mfg_sources import _Api, _rows, _Sql


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


_ISSUED = "SELECT MAX(t.IssQty)"
_REPLENISHED = "SELECT MAX(t.ReplenishQty)"
_QUALIFIED = "SELECT MAX(t.QualifiedInQty)"
_LINES = "ORDER BY b.irowno"
_OUT = "AS h ON h.ID = b.ID"
_OPTION = "COUNT(*)) + N'|' + ISNULL(MAX("
_SET = "UPDATE dbo.AccInformation"


def _run(op: str, api: _Api, answers: dict[str, list[str]]) -> tuple[str, str]:
    operator = SimpleNamespace(acc="803", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=object(), operator=operator, year="2026", today="2026-10-02", bag={})
    td = mock.Mock(side_effect=lambda key: "RD-" + key.rsplit(".", 1)[-1])
    with mock.patch.object(sp, "run_guarded", _Sql(answers)), mock.patch.object(sp, "invoke", api), \
            mock.patch.object(mfg, "td", td), mock.patch.object(more, "td", td):
        return more.MFG_STOCK_MORE_OPS[op](env, CaseSpec("s", "s"), Step("custom"))  # type: ignore[arg-type]


class RegistryTests(unittest.TestCase):
    def test_cases_are_registered(self) -> None:
        names = known_names()
        for spec in more.mfg_stock_more_cases():
            self.assertEqual(names.count(spec.name), 1, spec.name)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name), spec.name)
            self.assertEqual(spec.exclusive, spec.name == "material-out-supplement-apply")

    def test_samples_pass_the_guard(self) -> None:
        for name, query in mo_made.mo_made_samples():
            self.assertEqual(sql_block_reason(query), "", name)

    def test_option_value_is_checked(self) -> None:
        with self.assertRaises(ValueError):
            sql.supplement_option_set_sql("True'", "False")


class ReplayTests(unittest.TestCase):
    def _supplement(self, extra: list[str]) -> tuple[_Api, tuple[str, str]]:
        api = _Api()
        answers = {"ORDER BY c.used": _rows("10|11|W1|I1|D901"), _ISSUED: _rows("1", "2", "3", "1"),
                   _REPLENISHED: _rows(*extra), _LINES: _rows("91")}
        return api, _run("material_out_supplement", api, answers)

    def test_supplement_cycle(self) -> None:
        api, (status, detail) = self._supplement(["0", "1", "2", "0"])
        self.assertEqual(status, "PASS", detail)
        self.assertIs(api.of("generate")[0]["head"]["biscomplement"], True)
        self.assertEqual([name for name, _ in api.calls], ["generate", "update", "verify", "verify", "delete"])

    def test_supplement_quantity_must_move(self) -> None:
        _api, (status, detail) = self._supplement(["0", "0"])
        self.assertEqual((status, "补料" in detail), ("FAIL", True))

    def _apply(self, api: _Api, restored: str) -> tuple[str, str]:
        answers = {_SET: _rows("1", "1"), _OPTION: _rows("1|False", restored), "ORDER BY c.used": _rows("10|11|W1|I1|D901")}
        return _run("material_out_supplement_apply", api, answers)

    def test_option_on_is_refused_and_restored(self) -> None:
        refused = (409, {"code": "state_mismatch", "message": "必有补料申请单"})
        self.assertEqual(self._apply(_Api(refused), "1|False")[0], "PASS")
        self.assertEqual(self._apply(_Api(refused), "1|True")[0], "FAIL")
        saved = _Api()
        self.assertEqual(self._apply(saved, "1|False")[0], "FAIL")
        self.assertEqual([name for name, _ in saved.calls], ["generate", "delete"])

    def test_add_line_names_the_second_order(self) -> None:
        api = _Api()
        answers = {"JOIN c AS y": _rows("10|11|20|21|W1"), _ISSUED: _rows("0|5", "2|6", "0|5"), _OUT: _rows("2|2|1||3.0000|0")}
        status, detail = _run("material_out_add_line", api, answers)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(api.of("update")[0]["lines"], [{"op": "add", "source_line_id": 21, "iquantity": 1}])

    def test_orders_are_made_when_none_fits(self) -> None:
        api = _Api()
        answers = {"FROM c AS x JOIN c AS y": ["", *_rows("5|51|6|61|W1")], "TOP (1)\n  N'ROW:' + CONVERT(varchar(20), d.MoId)": _rows("1|2|W1|0"),
                   "mom_motype": _rows("I1|D901|T1|W1"), _QUALIFIED: _rows("0|0", "1|1", "0|0"), _OUT: _rows("2|2|0||2.0000|0")}
        status, detail = _run("product_in_mo_add_line", api, answers)
        self.assertEqual(status, "PASS", detail)
        made = api.of("create")
        self.assertEqual([one["type"] for one in made], ["production_order", "production_order"])
        self.assertEqual(made[0]["lines"][0]["wh_code"], "W1")
        self.assertEqual([one["type"] for one in api.of("delete")], ["product_in", "production_order", "production_order"])


if __name__ == "__main__":
    unittest.main()
