"""销售出库单修改（vouchers/update type=sale_out）的表头扩展自定义项 chdefineN（co_edit_pins，同发货单）。

合法请求原样转给桥（含预演），可以只改这些；形状不对的 400 且不调桥；空串原样转给桥（桥当作没给），JSON null 不接受。
列是否存在、列宽、回读、来源是不是发货单由桥判断。
"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_edit_pins import SALE_OUT_EDIT_PINS_HELP, check_update_pins
from u8co_api.co_models_edit_help import UPDATE_HEAD_HELP

_HEAD = {"chdefine5": 1234.5, "chdefine6": 10, "chdefine7": 2468.5, "chdefine8": "1220"}
_PATH = "/v1/co/vouchers/update"


def _update(head: dict, **extra) -> dict:
    return _auth(type="sale_out", id=9, head=head, **extra)


def test_head_defines_alone_are_forwarded() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_update(_HEAD))
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/update"
    assert payload["type"] == "sale_out"
    assert payload["head"] == _HEAD


def test_head_defines_preview_is_forwarded() -> None:
    fake = DryBridge()
    ok = _client(fake).post(_PATH, json=_update({"chdefine5": 1.5, "cmemo": "文本A"}, dry_run=True))
    assert ok.status_code == 200, ok.text
    assert ok.json()["dry_run"] is True
    assert fake.calls[0][1]["dry_run"] is True
    assert fake.calls[0][1]["head"] == {"chdefine5": 1.5, "cmemo": "文本A"}


def test_empty_is_forwarded_unchanged_and_null_is_refused() -> None:
    fake = FakeBridge()
    head = {"chdefine5": "", "CHDEFINE8": 12, "cmemo": "文本B"}
    ok = _client(fake).post(_PATH, json=_update(head))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["head"] == head
    denied = _client(fake).post(_PATH, json=_update({"chdefine5": None}))
    assert denied.status_code in (400, 422), denied.text
    assert len(fake.calls) == 1


def test_head_defines_together_with_lines() -> None:
    fake = FakeBridge()
    body = _update({"chdefine7": 3}, lines=[{"op": "update", "line_id": 5, "iquantity": 1}])
    ok = _client(fake).post(_PATH, json=body)
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["lines"] == [{"op": "update", "line_id": 5, "iquantity": 1}]


@pytest.mark.parametrize(
    ("head", "field"),
    (
        ({"chdefine5": True}, "head.chdefine5"),
        ({"chdefine6": "长" * 121}, "head.chdefine6"),
        ({"chdefine7": 1e13}, "head.chdefine7"),
        ({"chdefine0": 1}, "head.chdefine0"),
        ({"chdefine05": 1}, "head.chdefine05"),
        ({"chdefine100": 1}, "head.chdefine100"),
        ({"CHDEFINE08": 1.5}, "head.chdefine08"),
    ),
)
def test_bad_shape_is_rejected_before_bridge(head: dict, field: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_update(head))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert error["code"] == "bad_request"
    assert error["field"] == field
    assert fake.calls == []
    with pytest.raises(ValueError, match=field.replace(".", r"\.")):
        check_update_pins("sale_out", head, None)


def test_help_lists_the_sale_out_head_defines() -> None:
    assert "rdrecord32_extradefine" in SALE_OUT_EDIT_PINS_HELP
    assert "chdefineN" in UPDATE_HEAD_HELP


def test_negative_and_string_numbers_pass_the_shape_check() -> None:
    # 负数、数字文本照收；列类型与范围由桥按列目录判断。
    check_update_pins("sale_out", {"chdefine5": -10.5, "chdefine6": "-10.50", "chdefine7": "1224.3499999999999"}, None)


@pytest.mark.parametrize("value", (float("nan"), float("inf"), -float("inf")))
def test_non_finite_numbers_are_rejected(value: float) -> None:
    # JSON 正文送不出 NaN / inf（HTTP 客户端拒绝编码）；形状检查本身同样拒绝。
    with pytest.raises(ValueError, match=r"head\.chdefine5"):
        check_update_pins("sale_out", {"chdefine5": value}, None)


def test_line_extra_defines_are_forwarded_and_validated() -> None:
    fake = FakeBridge()
    lines = [{"op": "update", "line_id": 5, "cbdefine5": "文本A", "cbdefine6": 12.5}]
    ok = _client(fake).post(_PATH, json=_auth(type="sale_out", id=9, lines=lines))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["lines"] == lines
    for bad, field in (
        ([{"op": "update", "line_id": 5, "cbdefine0": "x"}], "lines.0.cbdefine0"),
        ([{"op": "update", "line_id": 5, "cbdefine05": "x"}], "lines.0.cbdefine05"),
        ([{"op": "update", "line_id": 5, "cbdefine100": "x"}], "lines.0.cbdefine100"),
        ([{"op": "update", "line_id": 5, "cbdefine5": True}], "lines.0.cbdefine5"),
        ([{"op": "update", "line_id": 5, "cbdefine5": "长" * 121}], "lines.0.cbdefine5"),
        ([{"op": "update", "line_id": 5, "cbdefine6": 1e13}], "lines.0.cbdefine6"),
    ):
        denied = _client(fake).post(_PATH, json=_auth(type="sale_out", id=9, lines=bad))
        assert denied.status_code == 400, (bad, denied.text)
        err = denied.json()["error"]
        assert err["code"] == "bad_request"
        assert err["field"] == field
    assert len(fake.calls) == 1
