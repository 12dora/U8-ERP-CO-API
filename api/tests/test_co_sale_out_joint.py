"""销售出库单修改的复合参数 dispatch、reverify（co_sale_out_joint，与桥 SaleOutJointReq 一致）。

合法请求原样转给桥（含预演）；别的类型带这两个键、形状不对的 400 且不调桥。来源核对、结账、超发货单、库存、事务由桥判断。
"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_sale_out_joint import SALE_OUT_JOINT_HELP

_PATH = "/v1/co/vouchers/update"
_LINES = [{"op": "update", "line_id": 5, "iquantity": 12}]
_DISP = {"id": 7, "lines": [{"line_id": 70, "iquantity": 12}], "reason": " 文本A "}


def _update(**extra) -> dict:
    body = {"type": "sale_out", "id": 9, "head": {"ddate": "2026-01-15"}, "lines": _LINES}
    body.update(extra)
    return _auth(**body)


def test_joint_is_forwarded_with_reason_trimmed() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_update(dispatch=_DISP, reverify=True))
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/update"
    assert payload["dispatch"] == {"id": 7, "lines": [{"line_id": 70, "iquantity": 12}], "reason": "文本A"}
    assert payload["reverify"] is True
    assert payload["head"] == {"ddate": "2026-01-15"}
    assert payload["lines"] == _LINES


def test_dispatch_date_only_and_unverify_are_forwarded() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_update(dispatch={"id": 7, "ddate": " 2026-01-14 "}, unverify=True))
    assert ok.status_code == 200, ok.text
    payload = fake.calls[0][1]
    assert payload["dispatch"] == {"id": 7, "ddate": "2026-01-14"}
    assert payload["unverify"] is True and "reverify" not in payload


def test_absent_keys_are_not_forwarded() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_update())
    assert ok.status_code == 200, ok.text
    payload = fake.calls[0][1]
    assert "dispatch" not in payload and "reverify" not in payload


def test_joint_preview_is_forwarded() -> None:
    fake = DryBridge()
    ok = _client(fake).post(_PATH, json=_update(dispatch={"id": 7, "lines": [{"line_id": 70, "iquantity": 1.5}]}, dry_run=True))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["dry_run"] is True
    assert fake.calls[0][1]["dispatch"]["lines"] == [{"line_id": 70, "iquantity": 1.5}]


@pytest.mark.parametrize(
    "extra",
    (
        {"type": "dispatch", "reverify": True},
        {"type": "sale_order", "dispatch": _DISP},
        {"reverify": "yes"},
        {"dispatch": {"id": 0, "lines": _DISP["lines"]}},
        {"dispatch": {"id": 7, "lines": []}},
        {"dispatch": {"id": 7, "lines": [{"line_id": 70, "iquantity": 0}]}},
        {"dispatch": {"id": 7, "lines": [{"line_id": 70, "iquantity": 1, "cmemo": "x"}]}},
        {"dispatch": {"id": 7, "lines": [{"line_id": 70, "iquantity": 1}, {"line_id": 70, "iquantity": 2}]}},
        {"dispatch": {"id": 7, "lines": _DISP["lines"], "reason": "长" * 121}},
        {"dispatch": {"id": 7, "lines": _DISP["lines"], "reason": "a\u0007"}},
        {"dispatch": {"id": 7, "lines": _DISP["lines"], "extra": 1}},
        {"dispatch": {"id": 7}},
        {"dispatch": {"id": 7, "ddate": "2026/01/14"}},
        {"dispatch": {"id": 7, "ddate": "2026-W03-1"}},
        {"dispatch": {"id": 7, "ddate": "2026-02-30"}},
        {"dispatch": {"id": 7, "ddate": 20260114}},
        {"unverify": "yes"},
        {"reverify": True, "unverify": True},
        {"type": "dispatch", "unverify": True},
    ),
)
def test_bad_joint_never_reaches_the_bridge(extra: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_update(**extra))
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


def test_change_route_refuses_joint_keys() -> None:
    fake = FakeBridge()
    body = _auth(type="dispatch", id=7, lines=[{"op": "update", "line_id": 70, "iquantity": 2}], reverify=True)
    denied = _client(fake).post("/v1/co/vouchers/change", json=body)
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


def test_help_names_the_codes() -> None:
    for word in ("period_closed", "over_dispatch", "stock_shortage", "outcome_unknown", "reverify", "unverify", "ddate"):
        assert word in SALE_OUT_JOINT_HELP
