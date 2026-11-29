"""固定资产卡片修改（fa_card_edit）的登记和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import fa_card_edit as fe
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.tags import bind_tags, conflicts
from co.e2e.tests import support
from co.e2e.tests.test_casespec_fa_eq import _DAY, _DRY, _Echo, _card_sql, _env, _err, _made

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_NEW = {"name": fe._NEW, "spec": fe._SPEC, "location": fe._SITE}
_OLD = {"name": fe._OLD, "spec": "", "location": ""}
_DRY_ROLLBACK = {"ok": True, "dry_run": True, "mode": "rollback", "warnings": ["locks_held"]}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _card(**fields: str) -> dict:
    return {"ok": True, "archive": "fa_card", "code": "00001", "fields": dict({"name": fe._OLD}, **fields)}


def _done(fields: dict, previous: dict) -> dict:
    return {"ok": True, "archive": "fa_card", "code": "00001", "fields": fields, "previous": previous}


def _answers() -> dict:
    stale = _err(409, "state_mismatch")
    stale.detail = {"current": {"name": fe._NEW, "spec": fe._SPEC, "location": fe._SITE}}
    return {
        "/v1/archives/create": [_DRY, _made("x")],
        "/v1/archives/update": [
            _DRY_ROLLBACK, _done(_NEW, _OLD), stale, _done(_OLD, _NEW),
            _err(400, "bad_request"), _err(400, "bad_request"), _err(404, "not_found"),
        ],
        "/v1/archives/get": [_card(), _card(name=fe._NEW, spec=fe._SPEC, location=fe._SITE), _card()],
        "/v1/archives/delete": [{"ok": True, "deleted": True}],
    }


def _run(client: _Echo, sql: object) -> tuple[str, str]:
    with mock.patch.object(sp, "run_guarded", sql):
        return fe.FA_CARD_EDIT_OPS["fa_card_edit"](_env(client), _SPEC, _STEP)


class RegistryTests(unittest.TestCase):
    def test_registered_once_with_op_and_tags(self) -> None:
        cases = fe.fa_card_edit_cases()
        self.assertEqual([spec.name for spec in cases], ["fa-card-edit"])
        self.assertEqual(known_names().count("fa-card-edit"), 1)
        self.assertTrue(ops_run.has_op(cases[0].steps[-1].sql_name))
        by_name = {spec.name: spec for spec in build_cases({})}

        def clash(left: str, right: str) -> bool:
            a, b = by_name[left], by_name[right]
            return conflicts(bind_tags(a, {}), bind_tags(b, {}), a.exclusive, b.exclusive)

        self.assertTrue(clash("fa-card-edit", "fa-card-cycle"))
        self.assertTrue(clash("fa-card-edit", "archive-read-fa-card"))


class CardEditTests(unittest.TestCase):
    def test_edit_cycle_passes(self) -> None:
        client = _Echo(_answers())
        status, detail = _run(client, _card_sql(["2001|1|00001", "2001|1|00001"]))
        self.assertEqual(status, "PASS", detail)
        updates = [fields for route, fields in client.calls if route.endswith("/archives/update")]
        self.assertEqual(updates[0]["dry_run"], True)
        self.assertEqual(updates[1]["fields"], _NEW)
        self.assertEqual(updates[1]["expect"], _OLD)
        self.assertEqual(updates[3]["fields"], _OLD)  # previous 原样改回
        self.assertEqual(client.calls[-1][0], "/v1/archives/delete")
        self.assertTrue(all(fields["date"] == _DAY for _route, fields in client.calls))

    def test_new_version_fails(self) -> None:
        client = _Echo(_answers())
        status, detail = _run(client, _card_sql(["2001|1|00001", "2002|2|00001"]))
        self.assertEqual(status, "FAIL")
        self.assertIn("不应新增版本", detail)

    def test_depreciated_period_is_na(self) -> None:
        client = _Echo({})
        status, _detail = _run(client, _card_sql([], depr="12"))
        self.assertEqual(status, "N/A")
        self.assertEqual(client.calls, [])


if __name__ == "__main__":
    unittest.main()
