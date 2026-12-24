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
        return self.answer


class PermWatchTests(unittest.TestCase):
    def _run(self, answer):
        return run(PermOps(answer), state_with(OLD), conf(perm_check=PERM))[0]

    def test_not_configured_means_no_call(self) -> None:
        report, _saved = run(PermOps(AssertionError("不应调用")), state_with(OLD))
        self.assertEqual((report.status, report.message), ("up", "设置无变化"))

    def test_complete_rights_stay_up_and_undeclared_is_not_an_alert(self) -> None:
        answer = reply(row("op001"), row("op002"))
        answer["accounts"][0]["undeclared"] = ["workflow/approve:qm_incoming_check"]
        report = self._run(answer)
        self.assertEqual((report.code, report.status), (0, "up"))
        self.assertEqual(report.message, "设置无变化；操作员权限无缺失")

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
        nothing = {"ok": True, "year": 2026, "accounts": []}
        for answer in (nothing, {**nothing, "unscoped": unscoped}):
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

    def test_bad_config_is_refused(self) -> None:
        for bad in ("x", {"api_url": "https://u8co.example.com"}, {**PERM, "token": "x"}, {**PERM, "api_url": "ftp://x"}):
            with self.subTest(bad=bad), self.assertRaises(ConfigError):
                conf(perm_check=bad)


if __name__ == "__main__":
    unittest.main()
