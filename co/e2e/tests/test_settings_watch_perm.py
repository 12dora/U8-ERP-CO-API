"""每日设置监视里的操作员权限自检：配置、消息和推送状态。用假的外部动作，不连服务。"""

from __future__ import annotations

import unittest
from unittest import mock

from co.client.u8co_errors import U8CoError
from co.e2e import settings_watch_conf as wconf
from co.e2e import settings_watch_perm as perm
from co.e2e.settings_parse import ConfigError
from co.e2e.tests.test_settings_watch import OLD, FakeOps, conf, run, state_with

PERM = {"api_url": "https://u8co.example.com", "token_file": "/t"}


def reply(*rows: dict) -> dict:
    return {"ok": True, "year": 2026, "accounts": [{"acc": "801", "operators": list(rows)}]}


def row(code: str, *operations: dict, user: str = "active") -> dict:
    return {"operator": code, "user": user, "supervisor": False, "operations": list(operations)}


def missing(*codes: str) -> dict:
    need = {"any_of": [{"code": code, "title": "示例" + code} for code in codes], "source": "u8"}
    return {"id": "vouchers/create:sale_order", "missing": [need]}


class PermOps(FakeOps):
    def __init__(self, answer) -> None:
        super().__init__(OLD)
        self.answer = answer

    def permissions(self, _conf) -> dict:
        if isinstance(self.answer, Exception):
            raise self.answer
        return {"replies": self.answer if isinstance(self.answer, list) else [self.answer]}


ENTRY = {"accounts": ["801"], "operator": "op001", "operations": ["vouchers/create:sale_order"]}
NOTHING = {"ok": True, "year": 2026, "accounts": []}


class PermWatchTests(unittest.TestCase):
    def _run(self, answer, *entries: dict):
        settings = {**PERM, "operators": list(entries)} if entries else PERM
        return run(PermOps(answer), state_with(OLD), conf(perm_check=settings))[0]

    def test_not_configured_means_no_call(self) -> None:
        report, _saved = run(PermOps(AssertionError("不应调用")), state_with(OLD))
        self.assertEqual((report.status, report.message), ("up", "设置无变化"))

    def test_complete_rights_stay_up_and_undeclared_is_not_an_alert(self) -> None:
        answer = reply(row("op001"), row("op002"))
        answer["accounts"][0]["undeclared"] = ["workflow/approve:qm_incoming_check"]
        report = self._run(answer)
        self.assertEqual((report.code, report.status), (0, "up"))
        self.assertEqual(report.message, "设置无变化；操作员权限无缺失（检查 2 人）")

    def test_missing_rights_push_down_first_in_the_message(self) -> None:
        report = self._run(reply(row("op001", missing("XX01", "XX02"), missing("XX01", "XX02"))))
        self.assertEqual((report.code, report.status), (1, "down"))
        self.assertTrue(report.message.startswith("操作员权限自检有问题：801 op001 缺 XX01（示例XX01）/XX02（示例XX02）；"))
        self.assertTrue(report.message.endswith("设置无变化"))

    def test_missing_and_disabled_operators_are_down(self) -> None:
        for user, text in (("missing", "801 op001 操作员不存在"), ("disabled", "801 op001 操作员已停用")):
            with self.subTest(user=user):
                report = self._run(reply(row("op001", user=user), row("op002")))
                self.assertEqual(report.status, "down")
                self.assertIn(text, report.message)

    def test_a_check_that_covered_nobody_is_down(self) -> None:
        unscoped = [{"accounts": ["801"], "caller": "app-a", "operations": ["vouchers/create:sale_order"]}]
        for answer in (NOTHING, {**NOTHING, "unscoped": unscoped}):
            with self.subTest(answer=answer):
                report = self._run(answer)
                self.assertEqual((report.code, report.status), (1, "down"))
                self.assertIn("没有检查任何操作员", report.message)

    def test_long_lists_are_cut(self) -> None:
        report = self._run(reply(*(row(f"op00{i}", missing("XX01")) for i in range(5))))
        self.assertIn("等 5 项", report.message)
        self.assertNotIn("op004", report.message)

    def test_a_failed_call_is_down(self) -> None:
        report = self._run(RuntimeError("u8co-api 返回 503 unavailable"))
        self.assertEqual(report.status, "down")
        self.assertIn("操作员权限自检失败：u8co-api 返回 503 unavailable", report.message)

    def test_fetch_hides_url_and_token_path(self) -> None:
        settings = wconf.PermCheckConf("https://u8co.example.com", "/no/such/token")
        with self.assertRaises(RuntimeError) as caught:
            perm.fetch(settings)
        self.assertNotIn("/no/such", str(caught.exception))
        with (
            mock.patch.object(perm, "resolve_api_token", return_value="t"),
            mock.patch.object(perm, "check_operations", side_effect=U8CoError(403, "forbidden", "x")),
            self.assertRaises(RuntimeError) as refused,
        ):
            perm.fetch(settings)
        self.assertEqual(str(refused.exception), "u8co-api 返回 403 forbidden")

    def test_listed_entries_count_when_the_default_scope_has_nobody(self) -> None:
        report = self._run([NOTHING, reply(row("op001"))], ENTRY)
        self.assertEqual((report.status, report.message), ("up", "设置无变化；操作员权限无缺失（检查 1 人）"))
        nobody = self._run([NOTHING, NOTHING], ENTRY)
        self.assertEqual(nobody.status, "down")
        self.assertIn("没有检查任何操作员", nobody.message)

    def test_operators_are_counted_once_across_calls_and_accounts(self) -> None:
        default = reply(row("op001"), row("op002"))
        default["accounts"].append({"acc": "802", "operators": [row("op001")]})
        report = self._run([default, reply(row("OP001"))], ENTRY)
        self.assertTrue(report.message.endswith("（检查 2 人）"))

    def test_the_same_problem_from_two_calls_is_shown_once(self) -> None:
        default = reply(row("op001", missing("XX01")))
        listed = reply(row("OP001", missing("XX01"), missing("XX02")))
        report = self._run([default, listed], ENTRY)
        self.assertTrue(
            report.message.startswith("操作员权限自检有问题：801 op001 缺 XX01（示例XX01）、XX02（示例XX02）；")
        )
        self.assertEqual(report.message.count("op001"), 1)
        self.assertNotIn("OP001", report.message)

    def test_a_stopped_operator_in_any_call_is_down(self) -> None:
        for answer in ([reply(row("op001")), reply(row("op001", user="disabled"))], [reply(row("op001", user="disabled")), reply(row("op001"))]):
            self.assertIn("801 op001 操作员已停用", self._run(answer, ENTRY).message)

    def test_unknown_ids_in_the_list_are_down_but_not_in_the_default_scope(self) -> None:
        default = reply(row("op001"))
        default["accounts"][0]["undeclared"] = ["workflow/approve:qm_incoming_check"]
        listed = reply(row("op001"))
        listed["accounts"][0]["undeclared"] = ["vouchers/creat:sale_order"]
        listed["accounts"].append({**listed["accounts"][0], "acc": "802"})
        report = self._run([default, listed], ENTRY)
        self.assertEqual((report.code, report.status), (1, "down"))
        self.assertTrue(
            report.message.startswith(
                "操作员权限自检有问题：perm_check.operators[0] 的操作编号没有登记依据：vouchers/creat:sale_order；"
            )
        )
        self.assertNotIn("qm_incoming_check", report.message)

    def test_fetch_calls_the_default_scope_then_each_listed_entry(self) -> None:
        second = {"accounts": ["801", "802"], "operator": "op002", "operations": ["archives/create:customer"]}
        settings = conf(perm_check={**PERM, "operators": [ENTRY, second]}).perm_check
        with (
            mock.patch.object(perm, "resolve_api_token", return_value="t"),
            mock.patch.object(perm, "check_operations", return_value=NOTHING) as call,
        ):
            self.assertEqual(perm.fetch(settings), {"replies": [NOTHING] * 3})
        self.assertEqual(
            [one.args[1] for one in call.call_args_list],
            [
                None,
                {"accounts": ["801"], "operators": ["op001"], "operations": ["vouchers/create:sale_order"]},
                {"accounts": ["801", "802"], "operators": ["op002"], "operations": ["archives/create:customer"]},
            ],
        )
        refusal = U8CoError(403, "account_not_allowed", "x")
        with (
            mock.patch.object(perm, "resolve_api_token", return_value="t"),
            mock.patch.object(perm, "check_operations", side_effect=[NOTHING, refusal]),
            self.assertRaises(RuntimeError) as refused,
        ):
            perm.fetch(settings)
        self.assertEqual(str(refused.exception), "u8co-api 返回 403 account_not_allowed（perm_check.operators[0]）")

    def test_operator_list_is_optional_and_parsed_strictly(self) -> None:
        self.assertEqual(conf(perm_check=PERM).perm_check.operators, ())
        entry = conf(perm_check={**PERM, "operators": [ENTRY]}).perm_check.operators[0]
        self.assertEqual((entry.accounts, entry.operator), (("801",), "op001"))
        self.assertEqual(entry.operations, ("vouchers/create:sale_order",))
        for bad, where in (
            ([], "perm_check.operators "),
            ({}, "perm_check.operators "),
            (["op001"], "operators[0]"),
            ([{**ENTRY, "extra": 1}], "operators[0]"),
            ([{**ENTRY, "accounts": []}], "operators[0].accounts"),
            ([{**ENTRY, "accounts": ["81"]}], "operators[0].accounts"),
            ([{**ENTRY, "accounts": ["801", "801"]}], "operators[0].accounts"),
            ([{**ENTRY, "operator": " "}], "operators[0] 缺少 operator"),
            ([{**ENTRY, "operations": []}], "operators[0].operations"),
            ([{**ENTRY, "operations": [""]}], "operators[0].operations"),
            ([ENTRY, {**ENTRY, "operator": "OP001"}], "operators[1]"),
        ):
            with self.subTest(bad=bad), self.assertRaises(ConfigError) as caught:
                conf(perm_check={**PERM, "operators": bad})
            self.assertIn(where, str(caught.exception))

    def test_bad_config_is_refused(self) -> None:
        for bad in ("x", {"api_url": "https://u8co.example.com"}, {**PERM, "token": "x"}, {**PERM, "api_url": "ftp://x"}):
            with self.subTest(bad=bad), self.assertRaises(ConfigError):
                conf(perm_check=bad)


if __name__ == "__main__":
    unittest.main()
