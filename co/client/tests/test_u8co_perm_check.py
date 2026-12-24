"""命令行 perm-check 与权限自检的调用、汇总。假的 HTTP 调用，不连服务。"""

from __future__ import annotations

import contextlib
import io
import json
import os
import unittest
from unittest import mock

from co.client import u8co_perm_check as perm
from co.client.u8co_cli import main

_TOKEN = "header.payload.signature"
_ENV = {"U8CO_API_URL": "https://u8co.example.com", "U8CO_API_TOKEN": _TOKEN}


def _row(code: str, *operations: dict, user: str = "active") -> dict:
    return {"operator": code, "user": user, "supervisor": False, "operations": list(operations)}


def _reply(*rows: dict) -> dict:
    return {"ok": True, "year": 2026, "accounts": [{"acc": "801", "operators": list(rows)}]}


def _run(argv: list[str], reply: dict | None = None) -> tuple[int, dict, list[tuple]]:
    calls: list[tuple] = []

    def fake(ep, method, target, payload=None):
        calls.append((ep.token, method, target, payload))
        return _reply(_row("op001")) if reply is None else reply

    out = io.StringIO()
    clean = {key: value for key, value in os.environ.items() if not key.startswith("U8CO_")}
    with (
        mock.patch.dict(os.environ, {**clean, **_ENV}, clear=True),
        mock.patch.object(perm, "api_request", fake),
        contextlib.redirect_stdout(out),
    ):
        code = main(argv)
    return code, json.loads(out.getvalue()), calls


class PermCheckTests(unittest.TestCase):
    def test_without_scope_the_service_decides(self) -> None:
        code, reply, calls = _run(["perm-check"])
        self.assertEqual((code, reply["ok"], reply["problems"]), (0, True, []))
        self.assertEqual(calls, [(_TOKEN, "POST", "/v1/co/perm/check_operations", {})])

    def test_scope_is_passed_through(self) -> None:
        argv = ["perm-check", "--acc", "801", "--operator", "op001", "--operator", "op002"]
        argv += ["--operation", "vouchers/create:sale_order", "--year", "2026"]
        payload = _run(argv)[2][0][3]
        self.assertEqual(
            payload,
            {
                "year": 2026,
                "accounts": ["801"],
                "operators": ["op001", "op002"],
                "operations": ["vouchers/create:sale_order"],
            },
        )

    def test_problems_set_the_exit_code(self) -> None:
        nothing = {"ok": True, "year": 2026, "accounts": [], "unscoped": [{"accounts": ["801"], "operations": ["a"]}]}
        cases = (
            (nothing, [perm.NOTHING_CHECKED]),
            (_reply(), [perm.NOTHING_CHECKED]),
            (_reply(_row("op001", user="missing")), ["801 op001 操作员不存在"]),
            (_reply(_row("op001"), _row("op002", user="disabled")), ["801 op002 操作员已停用"]),
        )
        for answer, expected in cases:
            with self.subTest(expected=expected):
                code, reply, _calls = _run(["perm-check"], answer)
                self.assertEqual((code, reply["problems"]), (1, expected))

    def test_problem_lines_group_by_operator(self) -> None:
        need = {"any_of": [{"code": "XX01", "title": "示例"}, {"code": "XX02"}], "source": "u8"}
        reply = _reply(_row("op001", *[{"id": "a", "missing": [need]}] * 2), _row("op002"))
        reply["accounts"][0]["undeclared"] = ["b"]
        self.assertEqual(perm.problem_lines(reply), ["801 op001 缺 XX01（示例）/XX02"])


if __name__ == "__main__":
    unittest.main()
