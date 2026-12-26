"""红字销售出库参照退货单用例（sale_red_out）的登记、接线、正文和补偿。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace

from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.env import Env
from co.e2e.casespec.picks import pick_keys
from co.e2e.casespec.runner import _HANDLERS
from co.e2e.casespec.sale_red_out import RO_BUILDERS, RO_CLEANUP, ro_cases, ro_out, ro_return
from co.e2e.casespec.sale_red_out_sql import RO_PACKS, ro_settle_sql, ro_sql
from co.e2e.casespec.steps import finish_call
from co.e2e.casespec.wiring import EDIT_BUILDERS, EDIT_PACKS, edit_samples, edit_sql, has_edit
from co.e2e.tests import support

_NAME = "sale-red-out"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env(focus: str = "100", **bag: str) -> Env:
    env = Env(None, None, None, "2026-11-28", "2026", "", dict({"ro_line": "11"}, **bag))  # type: ignore[arg-type]
    env.focus = focus
    return env


class _Replay:
    def __init__(self, answers: dict[str, list]) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        return self.answers[route].pop(0)


def _cleanup_env(client: _Replay, bag: dict[str, str]) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-11-28", bag=bag)


class RedOutCaseTests(unittest.TestCase):
    def test_registered_once_and_wired(self) -> None:
        self.assertEqual(known_names().count(_NAME), 1)
        self.assertEqual([spec.name for spec in ro_cases()], [_NAME])
        for key, fn in RO_BUILDERS.items():
            self.assertIs(EDIT_BUILDERS[key], fn)
        for pack in RO_PACKS:
            self.assertIn(pack, EDIT_PACKS)
        self.assertIn("more-ro-src", [name for name, _sql in edit_samples()])

    def test_needs_are_picked_and_steps_resolve(self) -> None:
        keys = set(pick_keys())
        spec = ro_cases()[0]
        self.assertTrue(spec.optional and spec.requires_login)
        for need in spec.needs:
            self.assertIn(need, keys)
        for step in spec.steps:
            self.assertIn(step.kind, _HANDLERS)
            if step.kind in ("pred", "stash"):
                self.assertTrue(has_edit(step.sql_name), step.sql_name)
                self.assertIn("ROW:", edit_sql(step.sql_name, "100", {}))

    def test_out_deleted_before_the_return(self) -> None:
        spec = ro_cases()[0]
        deletes = [(step.id_from, step.status) for step in spec.steps if step.route.endswith("/delete")]
        self.assertEqual(deletes, [("bag:ro_out", 200), ("bag:ro_ret", 200)])
        gens = [(step.id_from, step.status) for step in spec.steps if step.route.endswith("/generate")]
        self.assertEqual(gens, [("need", 200), ("bag:ro_ret", 409), ("bag:ro_ret", 200)])
        preds = [step.code for step in spec.steps if step.kind == "pred" and step.sql_name == "ro_outq"]
        self.assertEqual(preds, ["shift:-1:ro_outq", "same:ro_outq"])
        self.assertTrue({"new:sale_out", "new:sale_return", "src:dispatch:ro_src"} <= spec.tags)

    def test_exactly_one_out_is_asserted(self) -> None:
        spec = ro_cases()[0]
        step = [s for s in spec.steps if s.route.endswith("/generate") and s.status == 200][-1]
        self.assertIn(("ids", ""), step.checks)
        env = _env()
        one = {"ok": True, "id": 31, "type": "sale_out", "code": "X", "source_type": "sale_return", "lines": 1}
        self.assertEqual(finish_call(env, spec, step, 200, dict(one))[0], "PASS")
        self.assertEqual(finish_call(_env(), spec, step, 200, dict(one, ids=[31, 32]))[0], "FAIL")

    def test_load_request_fields_and_checks_are_separate(self) -> None:
        spec = ro_cases()[0]
        load = [step for step in spec.steps if step.route.endswith("/load")]
        self.assertEqual(len(load), 1)
        self.assertEqual(dict(load[0].fields), {"type": "sale_out", "id": "$id"})
        self.assertEqual(load[0].checks, (("lines#len", "1"),))
        for step in spec.steps:
            self.assertTrue(all(not key.endswith("#len") for key, _value in step.fields), step.route)

    def test_generates_register_ids_before_assertions(self) -> None:
        spec = ro_cases()[0]
        early = [(step.sql_name, step.early) for step in spec.steps if step.route.endswith("/generate")]
        self.assertEqual(early, [("ro_return", "ro_ret"), ("ro_out", "ro_out"), ("ro_out", "ro_out")])

    def test_early_id_is_stored_even_when_the_status_is_unexpected(self) -> None:
        spec = ro_cases()[0]
        refused = spec.steps[2]
        env = _env()
        verdict, _note = finish_call(env, spec, refused, 200, {"ok": True, "id": 31})
        self.assertEqual(verdict, "FAIL")
        self.assertEqual(env.bag["ro_out"], "31")
        env = _env()
        finish_call(env, spec, refused, 409, {"ok": False, "code": "state_mismatch", "message": "x"})
        self.assertNotIn("ro_out", env.bag)

    def test_all_returned_ids_are_registered_deduped_before_assertions(self) -> None:
        spec = ro_cases()[0]
        step = [s for s in spec.steps if s.route.endswith("/generate") and s.status == 200][-1]
        env = _env()
        verdict, _note = finish_call(env, spec, step, 200, {"ok": True, "id": 31, "ids": [31, 32, "33", 32, "x", 0]})
        self.assertEqual(verdict, "FAIL")
        self.assertEqual(env.bag["ro_out"], "31")
        self.assertEqual(env.bag["ro_out_all"], "31,32,33")
        finish_call(env, spec, step, 200, {"ok": True, "id": 34})
        self.assertEqual(env.bag["ro_out_all"], "31,32,33,34")


class RedOutBodyTests(unittest.TestCase):
    def test_return_body(self) -> None:
        body = ro_return(_env())
        self.assertEqual((body["type"], body["id"]), ("sale_return", 100))
        self.assertEqual(body["lines"], [{"source_line_id": 11, "quantity": 1}])

    def test_out_body_is_whole_return(self) -> None:
        body = ro_out(_env("200"))
        self.assertEqual(body, {"type": "sale_out", "id": 200, "source_type": "sale_return"})

    def test_bad_ids_raise(self) -> None:
        with self.assertRaises(ValueError):
            ro_return(_env(ro_line="1;DROP"))
        with self.assertRaises(ValueError):
            ro_out(_env("0"))


class RedOutCleanupTests(unittest.TestCase):
    def test_drops_out_before_the_return(self) -> None:
        client = _Replay(
            {
                "/v1/vouchers/verify": [{"ok": True}],
                "/v1/vouchers/delete": [{"ok": True, "deleted": True}, {"ok": True, "deleted": True}],
            }
        )
        note = RO_CLEANUP[_NAME](_cleanup_env(client, {"ro_out": "31", "ro_ret": "41"}), _NAME)
        self.assertIn("sale_out 31 已清理", note)
        self.assertIn("sale_return 41 已清理", note)
        deleted = [(fields["type"], fields["id"]) for route, fields in client.calls if route.endswith("/delete")]
        self.assertEqual(deleted, [("sale_out", 31), ("sale_return", 41)])
        verified = [fields["type"] for route, fields in client.calls if route.endswith("/verify")]
        self.assertEqual(verified, ["sale_return"])

    def test_every_registered_out_is_dropped_before_the_return(self) -> None:
        client = _Replay(
            {
                "/v1/vouchers/verify": [{"ok": True}],
                "/v1/vouchers/delete": [{"ok": True, "deleted": True}] * 4,
            }
        )
        bag = {"ro_out": "31", "ro_out_all": "31,32,33", "ro_ret": "41"}
        note = RO_CLEANUP[_NAME](_cleanup_env(client, bag), _NAME)
        for text in ("sale_out 31 已清理", "sale_out 32 已清理", "sale_out 33 已清理", "sale_return 41 已清理"):
            self.assertIn(text, note)
        deleted = [(fields["type"], fields["id"]) for route, fields in client.calls if route.endswith("/delete")]
        self.assertEqual(deleted, [("sale_out", 31), ("sale_out", 32), ("sale_out", 33), ("sale_return", 41)])

    def test_nothing_made(self) -> None:
        self.assertEqual(RO_CLEANUP[_NAME](_cleanup_env(_Replay({}), {}), _NAME), "没有新建的单据")


class RefuseRowTests(unittest.TestCase):
    def test_registered_and_flag_sql(self) -> None:
        self.assertIn("sale-red-out-refuse-row", known_names())
        self.assertIn("sale_red_out_refuse_row", ops_run._ops())
        self.assertIn("bSettleAll = 1 WHERE DLID = 7 AND iDLsID = 8", ro_settle_sql("7", "8", "1"))
        self.assertIn("bSettleAll = NULL", ro_settle_sql("7", "8", ""))
        for call in (lambda: ro_settle_sql("7", "8 OR 1=1", "0"), lambda: ro_settle_sql("7", "8", "2")):
            with self.assertRaises(ValueError):
                call()


class RedOutSqlTests(unittest.TestCase):
    def test_readbacks(self) -> None:
        self.assertIn("h.ID = 7", ro_sql("ro_shape", "7", {"ro_ret": "9"}))
        self.assertIn("N'9'", ro_sql("ro_shape", "7", {"ro_ret": "9"}))
        self.assertIn("x.DLID = 7", ro_sql("ro_outq", "7", {}))
        self.assertNotIn("ABS(", ro_sql("ro_outq", "7", {}))
        with self.assertRaises(ValueError):
            ro_sql("ro_outq", "7 OR 1=1", {})
        with self.assertRaises(ValueError):
            ro_sql("ro_shape", "7", {"ro_ret": "9;DROP"})
        with self.assertRaises(ValueError):
            ro_sql("nope", "7", {})


if __name__ == "__main__":
    unittest.main()
