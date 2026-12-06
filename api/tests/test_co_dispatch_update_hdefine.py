"""发货单修改（vouchers/update type=dispatch）的表头扩展自定义项 chdefineN（co_edit_pins）。

合法请求原样转给桥（含预演），形状不对的 400 且不调桥；空串原样转给桥（桥按生单的做法当作没给），JSON null 不接受。
列是否存在、列宽、回读由桥判断。
"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_edit_pins import (
    DISPATCH_EDIT_PINS_HELP,
    check_dispatch_head_pins,
    check_update_pins,
    refuse_change_pins,
)
from u8co_api.co_models_change import CHANGE_HELP
from u8co_api.co_models_edit_help import UPDATE_HEAD_HELP

_HEAD = {"chdefine1": "DEMO-001", "chdefine2": "文本A", "chdefine3": 1.5, "chdefine4": 2, "cmemo": "文本B"}
_PATH = "/v1/co/vouchers/update"


def _update(head: dict, **extra) -> dict:
    return _auth(type="dispatch", id=9, head=head, **extra)


def test_dispatch_head_defines_are_forwarded() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_update(_HEAD))
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/update"
    assert payload["type"] == "dispatch"
    assert payload["head"] == _HEAD


def test_dispatch_head_defines_preview_is_forwarded() -> None:
    fake = DryBridge()
    ok = _client(fake).post(_PATH, json=_update({"chdefine1": "DEMO-001"}, dry_run=True))
    assert ok.status_code == 200, ok.text
    assert ok.json()["dry_run"] is True
    assert fake.calls[0][1]["dry_run"] is True
    assert fake.calls[0][1]["head"] == {"chdefine1": "DEMO-001"}


def test_empty_is_forwarded_unchanged_and_null_is_refused() -> None:
    # 桥按生单的做法把空串当作没给（不写、不清空），API 不改写；JSON null 同其它表头字段在请求模型里拒绝。
    fake = FakeBridge()
    head = {"chdefine2": "", "CHDEFINE99": "文本A", "cmemo": "文本B"}
    ok = _client(fake).post(_PATH, json=_update(head))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["head"] == head
    denied = _client(fake).post(_PATH, json=_update({"chdefine1": None}))
    assert denied.status_code in (400, 422), denied.text
    assert len(fake.calls) == 1
    check_dispatch_head_pins({"chdefine1": None})


def test_head_defines_together_with_lines() -> None:
    fake = FakeBridge()
    body = _update({"chdefine5": "文本A"}, lines=[{"op": "update", "line_id": 5, "iquantity": 1}])
    ok = _client(fake).post(_PATH, json=body)
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["lines"] == [{"op": "update", "line_id": 5, "iquantity": 1}]


_REJECTS = (
    ({"chdefine1": True}, "head.chdefine1"),
    ({"chdefine2": "长" * 121}, "head.chdefine2"),
    ({"chdefine3": 1e13}, "head.chdefine3"),
    ({"chdefine0": "文本A"}, "head.chdefine0"),
    ({"chdefine07": "文本A"}, "head.chdefine07"),
    ({"chdefine100": "文本A"}, "head.chdefine100"),
    ({"CHDEFINE07": 1.5}, "head.chdefine07"),
    ({"chdefine": "文本A"}, "head.chdefine"),
)


@pytest.mark.parametrize(("head", "field"), _REJECTS)
def test_bad_shape_is_rejected_before_bridge(head: dict, field: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_update(head))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert error["code"] == "bad_request"
    assert error["field"] == field
    assert fake.calls == []
    with pytest.raises(ValueError, match=field.replace(".", r"\.")):
        check_dispatch_head_pins(head)


def test_other_types_keep_their_own_rules() -> None:
    # 只查发货单；销售订单仍走 co_sale_pins（修改时空串清空），其它类型不在这里查 chdefine（由桥的名单判断）。
    check_update_pins("sale_invoice", {"chdefine07": True}, None)
    check_update_pins("sale_order", {"cgatheringplan": ""}, None)
    with pytest.raises(ValueError, match=r"head\.chdefine1"):
        check_update_pins("dispatch", {"chdefine1": [1]}, None)


def test_help_lists_the_dispatch_head_defines() -> None:
    assert "chdefineN" in DISPATCH_EDIT_PINS_HELP
    assert DISPATCH_EDIT_PINS_HELP in UPDATE_HEAD_HELP


@pytest.mark.parametrize(
    ("head", "field"),
    (
        ({"chdefine1": "DEMO-001"}, "head.chdefine1"),
        ({"cmemo": "文本A", "CHDEFINE2": ""}, "head.chdefine2"),
        ({"chdefine3": True}, "head.chdefine3"),
        ({"chdefine07": 1.5}, "head.chdefine07"),
    ),
)
def test_change_refuses_head_defines_like_the_bridge(head: dict, field: str) -> None:
    # 已审核发货单的变更不收表头扩展自定义项（含空串、形状不对的），与桥一样 400「不能修改字段 x」，不调桥。
    fake = FakeBridge()
    denied = _client(fake).post("/v1/co/vouchers/change", json=_update(head))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert error["code"] == "bad_request"
    assert error["field"] == field
    assert "不能修改字段" in error["message"]
    assert fake.calls == []


def test_change_keeps_other_types_and_fields() -> None:
    fake = FakeBridge()
    ok = _client(fake).post("/v1/co/vouchers/change", json=_auth(type="dispatch", id=9, head={"cmemo": "文本A"}))
    assert ok.status_code == 200, ok.text
    body = {"type": "sale_order", "head": {"chdefine1": "文本A"}}
    assert refuse_change_pins(body) is body
    assert refuse_change_pins(None) is None
    assert "chdefineN" in CHANGE_HELP
