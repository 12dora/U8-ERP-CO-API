"""期初余额与附件列表用例（report_openings）的登记和回放核对。不连接服务器。"""

from __future__ import annotations

import unittest
from types import SimpleNamespace

from co.client.u8co_client import U8CoError

from co.e2e.casespec import ops_run
from co.e2e.casespec.catalog import known_names
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.report_openings import (
    gl_attachments,
    meta_view,
    meta_view_problem,
    open_rpt_cases,
    opening_arap,
    opening_gl,
    opening_stock,
    voucher_attachments,
    voucher_view,
    view_problem,
)
from co.e2e.casespec.tags import auto_tags
from co.e2e.tests import support

_SPEC = CaseSpec("s", "s")
_STEP = Step("custom")
_OPEN = "/v1/reports/opening_balance"
_GL_ATT = "/v1/gl/vouchers/attachments/list"
_ATT = "/v1/vouchers/attachments/list"
_VIEW = "/v1/vouchers/view"
_META_VIEW = "/v1/meta/view"


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class _Replay:
    def __init__(self, answers: dict[str, list]) -> None:
        self.answers = {key: list(val) for key, val in answers.items()}
        self.calls: list[tuple[str, dict]] = []

    def call(self, route: str, fields: dict) -> dict:
        self.calls.append((route, dict(fields)))
        got = self.answers[route].pop(0)
        if isinstance(got, U8CoError):
            raise got
        return got


def _env(client: object) -> SimpleNamespace:
    operator = SimpleNamespace(acc="801", year="2026", code="OP-001", password="pw")
    return SimpleNamespace(client=client, operator=operator, year="2026", today="2026-09-28", bag={})


def _open(module: str, rows: list[dict], **extra: object) -> dict:
    body = {"ok": True, "module": module, "start_date": "2024-12-01", "opening_year": 2024, "posted": True,
            "items": rows, "next": None}
    body.update(extra)
    return body


_AR_ROW = {"partner_code": "C1", "debit": 10.0, "credit": 4.0, "balance_dir": "借", "balance_debit": 6.0,
           "balance_credit": 0.0}
_TRIAL = {"debit": 5.0, "credit": 5.0, "difference": 0.0, "balanced": True}


class OpenCaseTests(unittest.TestCase):
    def test_cases_registered_with_ops_and_tags(self) -> None:
        names = known_names()
        for spec in open_rpt_cases():
            self.assertEqual(names.count(spec.name), 1, spec.name)
            self.assertTrue(spec.requires_login)
            self.assertTrue(spec.routes)
            self.assertTrue(auto_tags(spec))
            self.assertTrue(all(ops_run.has_op(step.sql_name) for step in spec.steps))

    def test_stock_opening(self) -> None:
        row = {"wh_code": "07", "inv_code": "I1", "lines": 1}
        client = _Replay({_OPEN: [_open("stock", [row])]})
        self.assertEqual(opening_stock(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[0][1]["module"], "stock")
        bad = _Replay({_OPEN: [_open("stock", [row], posted="1")]})
        self.assertEqual(opening_stock(_env(bad), _SPEC, _STEP)[0], "FAIL")
        empty = _Replay({_OPEN: [_open("stock", [])]})
        self.assertEqual(opening_stock(_env(empty), _SPEC, _STEP)[0], "N/A")

    def test_arap_balance_direction(self) -> None:
        pages = [_open("arap", [_AR_ROW], side="ar"), _open("arap", [], side="ap")]
        self.assertEqual(opening_arap(_env(_Replay({_OPEN: pages})), _SPEC, _STEP)[0], "PASS")
        wrong = dict(_AR_ROW, balance_dir="贷")
        pages = [_open("arap", [wrong], side="ar")]
        status, detail = opening_arap(_env(_Replay({_OPEN: pages})), _SPEC, _STEP)
        self.assertEqual(status, "FAIL")
        self.assertIn("余额方向", detail)

    def test_gl_trial_must_balance(self) -> None:
        pages = [_open("gl", []), _open("gl", [], period=12, trial=_TRIAL), _open("gl", [], dim="customer")]
        client = _Replay({_OPEN: pages})
        self.assertEqual(opening_gl(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[1][1]["fiscal_year"], 2024)
        off = dict(_TRIAL, credit=4.0, balanced=False)
        pages = [_open("gl", []), _open("gl", [], period=12, trial=off), _open("gl", [], dim="customer")]
        status, detail = opening_gl(_env(_Replay({_OPEN: pages})), _SPEC, _STEP)
        self.assertEqual(status, "FAIL")
        self.assertIn("试算", detail)

    def test_gl_attachments(self) -> None:
        key = {"period": 9, "sign": "转", "no": 3}
        payload = {"ok": True, "voucher": dict(key, attachments=2), "items": [], "truncated": False}
        client = _Replay({"/v1/gl/vouchers/list": [{"items": [key]}], _GL_ATT: [payload]})
        self.assertEqual(gl_attachments(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[1][1]["sign"], "转")
        empty = _Replay({"/v1/gl/vouchers/list": [{"items": []}]})
        self.assertEqual(gl_attachments(_env(empty), _SPEC, _STEP)[0], "N/A")

    def test_voucher_attachments_and_missing(self) -> None:
        listed = {"items": [{"id": 5}]}
        payload = {"ok": True, "type": "sale_order", "id": 5, "items": [{"stored": "file_server"}]}
        missing = U8CoError(404, "not_found", "销售订单不存在")
        client = _Replay({"/v1/vouchers/list": [listed], _ATT: [payload, missing]})
        self.assertEqual(voucher_attachments(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[-1][1]["id"], 2147483647)
        found = _Replay({"/v1/vouchers/list": [listed], _ATT: [payload, payload]})
        self.assertEqual(voucher_attachments(_env(found), _SPEC, _STEP)[0], "FAIL")

    def test_voucher_view_shape_and_missing(self) -> None:
        listed = {"items": [{"id": 5}]}
        missing = U8CoError(404, "not_found", "产品检验单不存在")
        client = _Replay({"/v1/vouchers/list": [listed], _VIEW: [_view(), missing]})
        self.assertEqual(voucher_view(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[1][1]["type"], "qm_product_check")
        self.assertEqual(client.calls[-1][1]["id"], 2147483647)
        found = _Replay({"/v1/vouchers/list": [listed], _VIEW: [_view(), _view()]})
        self.assertEqual(voucher_view(_env(found), _SPEC, _STEP)[0], "FAIL")
        empty = _Replay({"/v1/vouchers/list": [{"items": []}]})
        self.assertEqual(voucher_view(_env(empty), _SPEC, _STEP)[0], "N/A")

    def test_view_problem_flags_bad_shapes(self) -> None:
        self.assertEqual(view_problem(_view(), 5), "")
        shown = _view(head=[{"name": "a", "label": None, "value": True, "display": "文本A"}])
        self.assertEqual(view_problem(shown, 5), "")
        self.assertEqual(view_problem(_view(head=[{"name": "a", "label": None, "value": 1, "display": None}]), 5), "")
        bad = (
            _view(id=6),
            _view(vt_id=0),
            _view(vt_id=True),
            _view(code=3),
            _view(head=[{"name": "CCODE", "label": None, "value": 1}]),
            _view(head=[{"name": "a", "label": None, "value": 1}, {"name": "a", "label": None, "value": 2}]),
            _view(head=[{"name": "a", "label": None, "value": [1]}]),
            _view(head=[{"name": "a", "label": None, "value": 1, "display": 1}]),
            _view(columns=[{"name": "c", "label": 1}]),
            _view(lines=[{"other": 1}]),
            _view(lines=[{"c": {"x": 1}}]),
            _view(skipped=-1),
            _view(truncated="no"),
        )
        for payload in bad:
            with self.subTest(payload=payload):
                self.assertNotEqual(view_problem(payload, 5), "")


class MetaViewCaseTests(unittest.TestCase):
    def test_meta_view_shape(self) -> None:
        client = _Replay({_META_VIEW: [_meta()]})
        self.assertEqual(meta_view(_env(client), _SPEC, _STEP)[0], "PASS")
        self.assertEqual(client.calls[0][1]["type"], "qm_product_check")
        self.assertNotIn("id", client.calls[0][1])
        blank = _meta(templates=[_tpl(head=[])])
        self.assertEqual(meta_view(_env(_Replay({_META_VIEW: [blank]})), _SPEC, _STEP)[0], "FAIL")

    def test_meta_view_problem_flags_bad_shapes(self) -> None:
        self.assertEqual(meta_view_problem(_meta()), "")
        self.assertEqual(meta_view_problem(_meta(default_vt=None)), "")
        self.assertEqual(meta_view_problem(_meta(masked_fields=["icost"])), "")
        bad = (
            _meta(type="sale_order"),
            _meta(card=""),
            _meta(templates=[]),
            _meta(default_vt=9002),
            _meta(templates=[_tpl(), _tpl()]),
            _meta(templates=[_tpl(vt_id=0)]),
            _meta(templates=[_tpl(vt_name=1)]),
            _meta(templates=[_tpl(head=[{"name": "A", "label": None, "enum": False}])]),
            _meta(templates=[_tpl(columns=[{"name": "c", "label": None, "enum": 1}])]),
            _meta(templates=[_tpl(skipped=-1)]),
            _meta(masked_fields="icost"),
        )
        for payload in bad:
            with self.subTest(payload=payload):
                self.assertNotEqual(meta_view_problem(payload), "")


def _tpl(**extra: object) -> dict:
    body = {
        "vt_id": 9001, "vt_name": "示例模板", "head": [{"name": "a", "label": "示例标题", "enum": False}],
        "columns": [{"name": "c", "label": None, "enum": True}], "skipped": 0,
    }
    body.update(extra)
    return body


def _meta(**extra: object) -> dict:
    body = {"ok": True, "type": "qm_product_check", "card": "QM04", "default_vt": 9001,
            "templates": [_tpl(), _tpl(vt_id=9002, vt_name=None, head=[])]}
    body.update(extra)
    return body


def _view(**extra: object) -> dict:
    body = {
        "ok": True, "type": "qm_product_check", "id": 5, "code": "DEMO-001", "vt_id": 354, "vt_name": "示例模板",
        "head": [{"name": "a", "label": "示例标题", "value": 1.5}, {"name": "b", "label": None, "value": 0, "display": "文本A"}],
        "columns": [{"name": "c", "label": "示例标题"}], "lines": [{"c": "文本B"}, {"c": None}],
        "skipped": 0, "truncated": False,
    }
    body.update(extra)
    return body


if __name__ == "__main__":
    unittest.main()
