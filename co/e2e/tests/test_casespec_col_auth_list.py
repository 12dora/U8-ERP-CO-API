"""字段权限的列表键名用例（col_auth_list）：登记，以及用假桥走完插入到删除。不连接服务器。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.e2e.casespec import col_auth as ca
from co.e2e.casespec import col_auth_list as cl
from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import Step
from co.e2e.casespec.tags import is_exclusive
from co.e2e.tests import support
from co.e2e.tests.test_casespec_col_auth import _SPEC, _Bridge, _env, _perm


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _ListBridge(_Bridge):
    """leak 里的路由不遮蔽。"""

    def __init__(self, leak: tuple[str, ...] = ()) -> None:
        super().__init__(cl.PLAN)
        self.leak = leak

    def payload(self, route: str) -> dict:
        if route == ca.SNAP:
            return super().payload(route)
        hide = self.denied and route not in self.leak
        value = None if hide else "V1"
        if route == cl.TRACE:
            body: dict = {"nodes": [{"type": "sale_out", "id": 7, "code": value, "date": "2024-01-02"}]}
        elif route == ca.LOAD:
            body = {"id": 7, "code": value, "head": {"cwhcode": value, "chandler": value, "ccode": value},
                    "state": {"verified": True, "verifier": value}}
        else:
            body = {"items": [{"id": 7, "doc_date": "2024-01-02", "wh_code": value, "verifier": value, "code": value}]}
        if hide:
            body["masked_fields"] = ["code", "verifier", "wh_code"]
        return body


def _run(bridge: _ListBridge) -> tuple[str, str]:
    with mock.patch.multiple(ca, row=bridge.row, send=bridge.send, ok=bridge.ok, perm_operator=_perm):
        return cl.LIST_KEY_OPS[cl.OP](_env(), _SPEC, Step("custom", sql_name=cl.OP))


class _FilterBridge(_Bridge):
    """按不可见列查询回 403；allow 里的请求字段照常放行。"""

    def __init__(self, allow: tuple[str, ...] = ()) -> None:
        super().__init__(cl.FILTER_PLAN)
        self.allow = allow

    def send(self, env: object, route: str, extra: dict) -> tuple[int, dict]:
        for path, body, field in cl.REFUSED:
            asked = all(extra.get(key) == value for key, value in body.items())
            if route == path and asked and self.denied and field not in self.allow:
                return 403, {"code": "no_permission", "field": field}
        if route == ca.SNAP:
            return 200, super().payload(route)
        return 200, {"items": []}


def _run_filters(bridge: _FilterBridge) -> tuple[str, str]:
    with mock.patch.multiple(ca, row=bridge.row, send=bridge.send, ok=bridge.ok, perm_operator=_perm):
        return cl.LIST_KEY_OPS[cl.FILTER_OP](_env(), _SPEC, Step("custom", sql_name=cl.FILTER_OP))


class ListFilterTests(unittest.TestCase):
    def test_pass_and_cleanup(self) -> None:
        bridge = _FilterBridge()
        status, detail = _run_filters(bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(bridge.calls, ["insert", "delete"])

    def test_any_accepted_filter_fails(self) -> None:
        for _path, _body, field in cl.REFUSED:
            bridge = _FilterBridge((field,))
            self.assertEqual(_run_filters(bridge)[0], "FAIL", field)
            self.assertEqual(bridge.calls, ["insert", "delete"], field)


class ListKeysTests(unittest.TestCase):
    def test_pass_and_cleanup(self) -> None:
        bridge = _ListBridge()
        status, detail = _run(bridge)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual(bridge.calls, ["insert", "delete"])

    def test_any_leak_fails(self) -> None:
        for route in (ca.LOAD, ca.LIST, ca.SEARCH, cl.TRACE):
            bridge = _ListBridge((route,))
            self.assertEqual(_run(bridge)[0], "FAIL", route)
            self.assertEqual(bridge.calls, ["insert", "delete"], route)

    def test_registered(self) -> None:
        names = known_names()
        for spec in cl.list_key_cases():
            self.assertEqual(names.count(spec.name), 1)
            self.assertTrue(is_exclusive(spec) and spec.optional)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))


if __name__ == "__main__":
    unittest.main()
