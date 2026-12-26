"""参照生成销售出库单的可选字段：指定单号 head.ccode、code_to_head（接收最终单号的表头扩展自定义项）、allow_over_dispatch（按库存选项超发）。

合法请求原样转给桥；形状、来源、字段名不对的 400 且不调桥，field 指到出错的位置；都不给时请求体不变。
编号规则、占用、列宽由桥判断。不连接服务器。
"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _client

_GEN = "/v1/co/vouchers/generate"
_LINES = [{"source_line_id": 1, "quantity": 1}]


def _body(**extra) -> dict:
    return _auth(**{"type": "sale_out", "id": 9, **extra})


@pytest.mark.parametrize("lines", (None, _LINES))
def test_code_and_names_are_forwarded(lines) -> None:
    fake = FakeBridge()
    head = {"cCode": "DEMO-001", "ddate": "2026-09-27", "cmemo": "文本A", "chdefine1": "文本B"}
    extra = {} if lines is None else {"lines": lines}
    ok = _client(fake).post(_GEN, json=_body(head=head, code_to_head=["chdefine5", "chdefine99"], **extra))
    assert ok.status_code == 200, ok.text
    payload = fake.calls[0][1]
    assert payload["head"] == head
    assert payload["code_to_head"] == ["chdefine5", "chdefine99"]


def test_preview_is_forwarded() -> None:
    fake = DryBridge()
    ok = _client(fake).post(_GEN, json=_body(head={"ccode": "DEMO-001"}, code_to_head=["chdefine5"], dry_run=True))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["code_to_head"] == ["chdefine5"]


def test_request_without_the_fields_is_unchanged() -> None:
    fake = FakeBridge()
    assert _client(fake).post(_GEN, json=_body(lines=_LINES)).status_code == 200
    assert "code_to_head" not in fake.calls[0][1]
    assert "allow_over_dispatch" not in fake.calls[0][1]
    assert "head" not in fake.calls[0][1]


@pytest.mark.parametrize("allow", (True, False))
def test_allow_over_dispatch_is_forwarded(allow) -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_GEN, json=_body(lines=_LINES, allow_over_dispatch=allow))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["allow_over_dispatch"] is allow


def test_red_takes_names_but_no_code() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_GEN, json=_body(source_type="sale_return", code_to_head=["chdefine5"]))
    assert ok.status_code == 200, ok.text
    denied = _client(fake).post(_GEN, json=_body(source_type="sale_return", head={"ccode": "DEMO-001"}))
    assert denied.status_code == 400
    assert denied.json()["error"]["field"] == "head.ccode"
    assert len(fake.calls) == 1


@pytest.mark.parametrize(
    ("extra", "field"),
    (
        ({"head": {"ccode": "DEMO|001"}}, "head.ccode"),
        ({"head": {"ccode": "A" * 31}}, "head.ccode"),
        ({"head": {"ccode": 1001}}, "head.ccode"),
        ({"head": {"ccode": "DEMO-001", "cCode": "DEMO-002"}}, "head.ccode"),
        ({"code_to_head": ["cdefine1"]}, "code_to_head.0"),
        ({"code_to_head": ["cbdefine1"]}, "code_to_head.0"),
        ({"code_to_head": ["chdefine5", "chdefine100"]}, "code_to_head.1"),
        ({"code_to_head": ["chdefine5", "CHDEFINE5"]}, "code_to_head.1"),
        ({"code_to_head": ["chdefine5"], "head": {"cHDefine5": "文本A"}}, "code_to_head.0"),
        ({"type": "dispatch", "lines": _LINES, "code_to_head": ["chdefine5"]}, "code_to_head"),
        ({"type": "dispatch", "lines": _LINES, "allow_over_dispatch": False}, "allow_over_dispatch"),
        ({"source_type": "sale_return", "lines": _LINES, "allow_over_dispatch": True}, "allow_over_dispatch"),
        ({"allow_over_dispatch": True}, "allow_over_dispatch"),
        ({"allow_over_dispatch": 1}, "allow_over_dispatch"),
        ({"lines": _LINES, "allow_over_dispatch": None}, "allow_over_dispatch"),
        ({"type": "dispatch", "lines": _LINES, "allow_over_dispatch": None}, "allow_over_dispatch"),
        ({"type": "sale_invoice", "lines": _LINES, "code_to_head": ["chdefine5"]}, "code_to_head"),
    ),
)
def test_bad_requests_are_rejected_before_the_bridge(extra: dict, field: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_GEN, json=_body(**extra))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert (error["code"], error["field"]) == ("bad_request", field)
    assert fake.calls == []


@pytest.mark.parametrize("extra", ({"code_to_head": []}, {"code_to_head": "chdefine5"}, {"code_to_head": [5]}, {"head": {"chandler": "op001"}}))
def test_other_shapes_are_rejected(extra: dict) -> None:
    fake = FakeBridge()
    assert _client(fake).post(_GEN, json=_body(**extra)).status_code == 400
    assert fake.calls == []
