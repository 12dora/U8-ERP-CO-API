"""合并检验的不良品处理单、来料合并检验（qm_merge_reject）与产品报检单超订单数量（qm_over_inspect）的登记、SQL 形状和回放。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest import mock

from co.e2e.casespec import flip_util as fu
from co.e2e.casespec import ops_run
from co.e2e.casespec import qm_merge_reject as qmr
from co.e2e.casespec import qm_over_inspect as qmo
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_merge_reject_sql import qm_merge_reject_samples
from co.e2e.casespec.qm_over_inspect_sql import over_option_set_sql, qm_over_inspect_samples
from co.e2e.casespec.qm_reject import PRODUCT, Pick
from co.e2e.casespec.samples import sample_sql
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = ("qm-merged-reject-cycle", "qm03-merge-cycle", "qm02-over-inspect", "qm02-hand-number")
_SPEC = CaseSpec("s", "s")
_PICK = Pick(0, 0, "", "01", "Sys03")


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


def _env() -> SimpleNamespace:
    operator = SimpleNamespace(acc="803", year="2026", code="op001", password="pw")
    return SimpleNamespace(client=object(), operator=operator, year="2026", today="2026-10-02", bag={})


class RegistryTests(unittest.TestCase):
    def test_registered(self) -> None:
        specs = {spec.name: spec for spec in qmr.qm_merge_reject_cases() + qmo.qm_over_cases()}
        self.assertEqual(set(specs), set(_NAMES))
        for name, spec in specs.items():
            self.assertEqual(known_names().count(name), 1)
            self.assertTrue(ops_run.has_op(spec.steps[0].sql_name))

    def test_samples_pass_the_guard(self) -> None:
        rows = sample_sql()
        for name, query in qm_merge_reject_samples() + qm_over_inspect_samples():
            self.assertIn((name, query), rows)
            self.assertIn("ROW:", query, name)
            if "UPDATE" not in query:
                self.assertEqual(sql_block_reason(query), "", name)
        with self.assertRaises(ValueError):
            over_option_set_sql("3")


class _Rejects:
    """两条合并明细（31、32）的假桥：按明细登记处理单，删除时回退。"""

    def __init__(self) -> None:
        self.made: dict[int, int] = {}
        self.next = 70

    def _sources(self) -> list[dict]:
        taken = set(self.made.values())
        return [{"source_line_id": one, "reject_remaining": 0 if one in taken else 1} for one in (31, 32)]

    def __call__(self, _client: object, route: str, fields: dict) -> tuple[int, dict]:
        if route.endswith("/load"):
            return 200, {"ok": True, "merge_sources": self._sources()}
        if route.endswith("/delete"):
            self.made.pop(fields["id"], None)
            return 200, {"ok": True}
        if not route.endswith("/generate"):
            return 200, {"ok": True}
        detail = fields["lines"][0]["source_line_id"]
        if detail not in (31, 32):
            return 400, {"ok": False, "code": "bad_request"}
        if detail in self.made.values():
            return 409, {"ok": False, "code": "state_mismatch"}
        if fields.get("dry_run"):
            return 200, {"ok": True, "dry_run": True, "detail": {"input": {"head": {"cinvcode": "I0001"}, "lines": [{}]}}}
        self.next += 1
        self.made[self.next] = detail
        return 200, {"ok": True, "id": self.next, "merge_sources": self._sources()}

    def sql(self, _env: object, query: str, _label: str) -> str:
        if "QMREJECTVOUCHER AS r" in query:
            return f"ROW:1|{self.made[self.next]}|1.0000|1|1\n"
        if "FOR XML PATH" in query:
            return "ROW:" + "".join("1" if one in self.made.values() else "0" for one in (31, 32)) + "\n"
        return "ROW:I0001\n" if "q.CINVCODE" in query else "ROW:0.0000|0|0.0000|0\n"


class RejectFlowTests(unittest.TestCase):
    def test_each_detail_gets_one_reject(self) -> None:
        fake = _Rejects()
        with mock.patch.object(sp, "invoke", fake), mock.patch.object(sp, "run_guarded", fake.sql):
            run = sp._Run(_env(), _SPEC)  # type: ignore[arg-type]
            for kind in ("报检", "撤销", "弃审"):
                run.undo.append(("/v1/vouchers/delete", {"type": "x", "id": 1}, kind))
            status, detail = qmr._rejects(run, PRODUCT, _PICK, 60, ["501", "502"])
        self.assertEqual(status, "PASS", detail)
        self.assertEqual((fake.made, run.undo), ({}, []))


class _Over:
    def __init__(self, strict: int = 409) -> None:
        self.option, self.declared, self.strict = "2", 1, strict
        self.hand, self.serial, self.leak = "0", 5, False

    def invoke(self, _client: object, route: str, fields: dict) -> tuple[int, dict]:
        if route.endswith("/delete"):
            self.declared = 1
            return 200, {"ok": True}
        if self.option == "2" and self.strict == 409:
            self.serial += self.leak
            return 409, {"ok": False, "code": "u8_rejected", "message": "累计报检量超过"}
        if not fields.get("dry_run"):
            self.declared = 12
            self.serial += self.hand == "1"
        return 200, {"ok": True, "id": 80, "code": "X-1"}

    def sql(self, _env: object, query: str, _label: str) -> str:
        if "VoucherHistory" in query:
            return f"ROW:1|{self.serial}\n"
        if "CINSPECTCODE" in query:
            return "ROW:X-1|0\n"
        if "VoucherNumber" in query:
            if "UPDATE" in query:
                self.hand = query.split("bAllowHandWork = ")[1][0]
                return "ROW:1\n"
            return f"ROW:{self.hand}\n"
        if "UPDATE" in query:
            self.option = query.split("cValue = N'")[1][0]
            return "ROW:1\n"
        if "AccInformation" in query:
            return f"ROW:{self.option}|1\n"
        if "TOP (1)" in query:
            return "ROW:10|11|12\n"
        return f"ROW:{self.declared}.0000|{int(self.declared > 10)}\n"


class OverInspectTests(unittest.TestCase):
    def _run(self, fake: _Over, case: object = qmo.qm02_over_inspect) -> tuple[str, str]:
        with mock.patch.object(fu, "invoke", fake.invoke), mock.patch.object(fu, "run_guarded", fake.sql), \
                mock.patch.object(qmo, "required_defines", lambda *_a: ({}, [])):
            return case(_env(), _SPEC, Step("custom"))  # type: ignore[arg-type]

    def test_follows_the_option_and_restores_it(self) -> None:
        fake = _Over()
        status, detail = self._run(fake)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual((fake.option, fake.declared), ("2", 1))

    def test_hand_number_is_taken_after_the_quantity_check(self) -> None:
        fake = _Over()
        status, detail = self._run(fake, qmo.qm02_hand_number)
        self.assertEqual(status, "PASS", detail)
        self.assertEqual((fake.option, fake.hand, fake.declared, fake.serial), ("2", "0", 1, 6))
        fake = _Over()
        fake.leak = True
        self.assertEqual(self._run(fake, qmo.qm02_hand_number)[0], "FAIL")
        self.assertEqual((fake.option, fake.hand), ("2", "0"))

    def test_strict_control_must_refuse(self) -> None:
        fake = _Over(strict=200)
        self.assertEqual(self._run(fake)[0], "FAIL")
        self.assertEqual(fake.option, "2")


if __name__ == "__main__":
    unittest.main()
