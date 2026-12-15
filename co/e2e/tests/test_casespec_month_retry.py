"""审核、弃审步骤在 sameMonth block 的通道上按单据存的日期登录重发（casespec.month_retry）。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import month_retry as m
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_FIELDS = {"acc": "801", "date": "2026-12-13", "id": 7, "action": "verify"}
_ENV = SimpleNamespace(today="2026-12-13")


def _blocked(detail: object) -> dict:
    return {"ok": False, "code": "cross_month", "detail": detail}


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class MonthRetryTests(unittest.TestCase):
    def test_decides_kind(self) -> None:
        self.assertEqual(
            m.month_retry(
                "/v1/vouchers/verify", "", _FIELDS, 409, _blocked({"type": "other_out"})
            ),
            "other_out",
        )
        self.assertEqual(
            m.month_retry(
                "/v1/dispatches/verify",
                "u8_rejected",
                _FIELDS,
                409,
                _blocked({"type": "dispatch"}),
            ),
            "dispatch",
        )

    def test_no_retry(self) -> None:
        detail = {"type": "dispatch", "doc_date": "2026-11-20"}
        no = m.month_retry
        self.assertIsNone(
            no("/v1/vouchers/verify", "cross_month", _FIELDS, 409, _blocked(detail))
        )
        self.assertIsNone(no("/v1/vouchers/update", "", _FIELDS, 409, _blocked(detail)))
        self.assertIsNone(no("/v1/vouchers/verify", "", _FIELDS, 200, {"ok": True}))
        self.assertIsNone(
            no(
                "/v1/vouchers/verify",
                "",
                _FIELDS,
                409,
                {"code": "u8_rejected", "detail": detail},
            )
        )
        self.assertIsNone(
            no("/v1/vouchers/verify", "", _FIELDS, 409, _blocked({**detail, "id": 3}))
        )
        self.assertIsNone(
            no("/v1/vouchers/verify", "", _FIELDS, 409, _blocked({"type": "transfer"}))
        )
        self.assertIsNone(no("/v1/vouchers/verify", "", _FIELDS, 409, _blocked(None)))
        self.assertIsNone(
            no("/v1/vouchers/verify", "", {**_FIELDS, "id": "7"}, 409, _blocked(detail))
        )

    def _retry(self, stored: str):
        out = f"ROW:{stored}\n" if stored else ""
        with mock.patch.object(m, "run_guarded", return_value=out) as run:
            step = SimpleNamespace(route="/v1/dispatches/verify", code="")
            got = m.retry_fields(
                _ENV,
                "dispatch-verify",
                step,
                _FIELDS,
                (409, _blocked({"type": "dispatch"})),
            )
        return got, run

    def test_retry_uses_stored_date(self) -> None:
        got, run = self._retry("2026-11-20")
        self.assertEqual(
            got, ({**_FIELDS, "date": "2026-11-20"}, "按单据日期 2026-11-20 重发")
        )
        self.assertIn(
            "FROM dbo.DispatchList AS h WHERE h.DLID = 7", run.call_args[0][1]
        )
        self.assertEqual(_FIELDS["date"], "2026-12-13")

    def test_same_month_or_unreadable_is_not_retried(self) -> None:
        self.assertIsNone(self._retry("2026-12-01")[0])
        self.assertIsNone(self._retry("")[0])

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in m.month_retry_samples():
            self.assertEqual(sql_block_reason(query), "", name)
            self.assertIn((name, query), rows)
        with self.assertRaises(ValueError):
            m.stored_day_sql("dispatch", 0)


if __name__ == "__main__":
    unittest.main()
