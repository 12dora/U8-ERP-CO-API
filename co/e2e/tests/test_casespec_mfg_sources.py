"""材料出库、产成品入库的多来源、红字、超量、替代料（mfg_sources）的登记、SQL 形状和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import mfg_sources as mfg
from co.e2e.casespec import ops_run
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.mfg_sources_sql import mfg_sources_samples, received_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _rows(*values: str) -> list[str]:
    return [f"ROW:{value}\n" for value in values]


class _Sql:
    """按 SQL 里的特征串依次回答（每个键一个队列）。"""

    def __init__(self, answers: dict[str, list[str]]) -> None:
        self.answers = {key: list(rows) for key, rows in answers.items()}

    def __call__(self, _env: object, query: str, _label: str) -> str:
        for key, rows in self.answers.items():
            if key in query and rows:
                return rows.pop(0)
        raise AssertionError("没有准备回答：" + query[:120])


class _Api:
    def __init__(self, generate: tuple[int, dict] | None = None) -> None:
        self.calls: list[tuple[str, dict]] = []
        self.generate = generate
        self.next = 4
        self.hide_red = False

    def __call__(self, _client: object, route: str, fields: dict) -> tuple[int, dict]:
        self.calls.append((route.rsplit("/", 1)[1], dict(fields)))
        if route.endswith(("/generate", "/create")):
            if self.generate is not None:
                return self.generate
            self.next += 1
            return 200, {"ok": True, "id": self.next}
        if route.endswith("/list"):
            return 200, {"ok": True, "items": self.listed(fields)}
        return 200, {"ok": True}

    def listed(self, fields: dict) -> list[dict]:
        return [{"id": self.next, "red": True}] if fields["filter"]["red"] is not self.hide_red else []

    def of(self, route: str) -> list[dict]:
        return [fields for name, fields in self.calls if name == route]


def _run(op: str, api: _Api, answers: dict[str, list[str]]) -> tuple[str, str]:
    operator = SimpleNamespace(acc="803", year="2026", code="OP-001", password="pw")
    env = SimpleNamespace(client=object(), operator=operator, year="2026", today="2026-10-02", bag={})
    with mock.patch.object(sp, "run_guarded", _Sql(answers)), mock.patch.object(sp, "invoke", api), \
            mock.patch.object(mfg, "td", lambda key: "RD-" + key.rsplit(".", 1)[-1]):
        return mfg.MFG_SOURCE_OPS[op](env, CaseSpec("s", "s"), Step("custom"))  # type: ignore[arg-type]


_ISSUED = "SELECT MAX(t.IssQty)"
_RECEIVED = "SELECT MAX(t.FsumQuantity)"


class RegistryTests(unittest.TestCase):
    def test_cases_are_registered(self) -> None:
        names = known_names()
        for spec in mfg.mfg_source_cases():
            self.assertEqual(names.count(spec.name), 1, spec.name)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name), spec.name)

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in mfg_sources_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            received_sql(("0",), ("x",))


class ReplayTests(unittest.TestCase):
    def _multi(self, deleted: str) -> tuple[_Api, tuple[str, str]]:
        api = _Api()
        answers = {
            "JOIN c AS y": _rows("10|11|20|21|W1"),
            _ISSUED: _rows("0|5", "2|7", "3|6", deleted),
            "AS h ON h.ID = b.ID": _rows("2|2|1||4.0000|0"),
            "ORDER BY b.irowno": ["ROW:91\nROW:92\n"],
        }
        return api, _run("material_out_multi_order", api, answers)

    def test_multi_order_cycle(self) -> None:
        api, (status, detail) = self._multi("0|5")
        self.assertEqual(status, "PASS", detail)
        body = api.of("generate")[0]
        self.assertEqual([one["id"] for one in body["sources"]], [10, 20])
        self.assertNotIn("lines", body)
        self.assertEqual(api.of("update")[0]["lines"], [
            {"op": "update", "line_id": 91, "iquantity": 3}, {"op": "update", "line_id": 92, "iquantity": 1}])
        self.assertEqual(len(api.of("update")), 1)
        self.assertEqual([name for name, _ in api.calls], ["generate", "update", "verify", "verify", "delete"])

    def test_multi_order_not_rolled_back_fails(self) -> None:
        _api, (status, detail) = self._multi("0|6")
        self.assertEqual(status, "FAIL")
        self.assertIn("删除后", detail)

    def _return(self, api: _Api) -> tuple[str, str]:
        answers = {
            "ORDER BY c.used": _rows("10|11|W1|I1|D901"),
            _ISSUED: _rows("1", "3", "1", "2", "3", "1"),
            "AS h ON h.ID = b.ID": _rows("1|1|1|MO1|-2.0000|0"),
            "ORDER BY b.irowno": _rows("91"),
        }
        return _run("material_out_return", api, answers)

    def test_red_missing_from_list_fails(self) -> None:
        api = _Api()
        api.hide_red = True
        status, detail = self._return(api)
        self.assertEqual((status, "filter.red" in detail), ("FAIL", True))

    def test_multi_project_names_the_source_line(self) -> None:
        api = _Api()
        wrong = {"code": "bad_request", "field": "sources.1.lines.0.citemcode", "message": "项目不存在"}
        answers = {"JOIN c AS y": _rows("10|11|20|21|W1"), _ISSUED: _rows("0|5", "0|5")}
        have = SimpleNamespace(first={"citem_class": "00", "citemcode": "P1"})
        real = api.__call__

        def answer(client: object, route: str, fields: dict) -> tuple[int, dict]:
            status, payload = real(client, route, fields)
            lines = fields["sources"][1]["lines"] if "sources" in fields else [{}]
            return (400, wrong) if lines[0].get("citemcode") == "~none~" else (status, payload)

        with mock.patch.object(mfg, "_projects", lambda _run: have), mock.patch.object(mfg, "_want_project") as want:
            status, detail = _run("material_out_multi_project", answer, answers)  # type: ignore[arg-type]
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([one.args[2]["citemcode"] for one in want.call_args_list], ["", "P1"])

    def test_return_sends_red_with_positive_quantity(self) -> None:
        api = _Api()
        status, detail = self._return(api)
        self.assertEqual(status, "PASS", detail)
        blue, red = api.of("generate")
        self.assertNotIn("red", blue["head"])
        self.assertIs(red["head"]["red"], True)
        self.assertEqual(red["lines"], [{"source_line_id": 11, "quantity": 2}])

    def test_over_receipt_accepts_either_answer(self) -> None:
        pick = {"q.CVOUCHTYPE": _rows("30|31|W1|4.0000|29"), "SELECT N'ROW:' + LTRIM(RTRIM(CONVERT(nvarchar(60), d.Status))": _rows("4")}
        refused = _Api((409, {"code": "u8_rejected", "message": "超过上限"}))
        status, detail = _run("product_in_over_receipt", refused, {**pick, _RECEIVED: _rows("0|0", "0|0")})
        self.assertEqual((status, "超过上限" in detail), ("PASS", True))
        self.assertEqual(refused.of("generate")[0]["lines"][0]["quantity"], 5)
        saved = _Api()
        status, detail = _run("product_in_over_receipt", saved, {**pick, _RECEIVED: _rows("0|0", "5|5", "0|0")})
        self.assertEqual(status, "PASS", detail)
        self.assertEqual([name for name, _ in saved.calls], ["generate", "close", "verify", "verify", "delete"])
        self.assertEqual(saved.of("close")[0]["line_ids"], [31])

    def test_nothing_to_pick_is_na(self) -> None:
        api = _Api()
        with mock.patch("co.e2e.casespec.qm_chain._not_ready", return_value="账套没有发布 QM04 的审批流"):
            status, _detail = _run("product_in_multi_check", api, {"JOIN c AS y": [""]})
        self.assertEqual((status, api.calls), ("N/A", []))


if __name__ == "__main__":
    unittest.main()
