"""销售报价单（sale_quote）：读取、列表、新增、修改、删除、审核的 API 层名单与桥 SaleQuoteFields 一致；
销售订单可参照报价单生单（lines 可省）；不能关闭。"""

from __future__ import annotations

from typing import get_args

import pytest
from pydantic import ValidationError

from tests.test_co_gate import FakeBridge, _client
from tests.test_co_core_routes import _auth
from u8co_api.co_gen_source import SOURCES
from u8co_api.co_models import CoCreateIn, CreateType, DeleteType, VerifyType, VoucherType
from u8co_api.co_models_edit import CloseType, CoGenerateIn, CoUpdateIn, GenerateType, UpdateType
from u8co_api.co_models_reports_trace import TRACE_KINDS

_KIND = "sale_quote"
_HEAD = {"cCusCode": "C900001", "cSTCode": "01", "cDepCode": "D901", "cDefine1": "x"}
_LINE = {"cInvCode": "I0001", "iQuantity": 10, "iTaxUnitPrice": 113, "iTaxRate": 13, "cFree1": "a", "cDefine22": "y"}


def test_type_lists() -> None:
    assert _KIND in get_args(VoucherType)
    assert _KIND in TRACE_KINDS
    for writable in (VerifyType, CreateType, DeleteType, UpdateType):
        assert _KIND in get_args(writable)
    assert _KIND not in get_args(CloseType)
    assert "sale_order" in get_args(GenerateType)
    assert SOURCES["sale_order"] == (_KIND,)


def test_create_accepts_standard_fields() -> None:
    body = CoCreateIn.model_validate(_auth(type=_KIND, head=_HEAD, lines=[_LINE]))
    assert (body.type, body.lines) == (_KIND, [_LINE])


@pytest.mark.parametrize(
    ("head", "line"),
    [
        ({"cCusCode": "C900001"}, _LINE),
        ({"cSTCode": "01"}, _LINE),
        (_HEAD, {"cInvCode": "I0001"}),
        (_HEAD, {"iQuantity": 1}),
        (dict(_HEAD, cWhCode="W01"), _LINE),
        (dict(_HEAD, dPreDateBT="2026-10-01"), _LINE),
        (dict(_HEAD, cDefine17="x"), _LINE),
        (dict(_HEAD, dDate="2026/10/01"), _LINE),
        (_HEAD, dict(_LINE, cWhCode="W01")),
        (_HEAD, dict(_LINE, cDefine21="x")),
        (_HEAD, dict(_LINE, cFree11="x")),
        (_HEAD, dict(_LINE, iQuantity=0)),
        (_HEAD, dict(_LINE, iQuantity=-5)),
        (_HEAD, dict(_LINE, iQuantity="abc")),
        (_HEAD, dict(_LINE, iQuantity=True)),
    ],
)
def test_create_refuses(head: dict, line: dict) -> None:
    with pytest.raises(ValidationError):
        CoCreateIn.model_validate(_auth(type=_KIND, head=head, lines=[line]))


def test_update_lines_by_op() -> None:
    rows = [
        {"op": "update", "line_id": 5, "iQuantity": 4},
        {"op": "delete", "line_id": 6},
        {"op": "add", "cInvCode": "I0002", "iQuantity": 3},
    ]
    ok = CoUpdateIn.model_validate(_auth(type=_KIND, id=3, head={"cMemo": "改"}, lines=rows))
    assert ok.lines == rows
    for head in ({"cCode": "0000000001"}, {"cVerifier": "x"}):
        with pytest.raises(ValidationError):
            CoUpdateIn.model_validate(_auth(type=_KIND, id=3, head=head))


@pytest.mark.parametrize(
    ("head", "line"),
    [
        ({"cWhCode": "W01"}, None),
        ({"dDate": "2026/10/01"}, None),
        (None, {"op": "add", "cInvCode": "I0002"}),
        (None, {"op": "add", "iQuantity": 3}),
        (None, {"op": "add", "cInvCode": "I0002", "iQuantity": 0}),
        (None, {"op": "update", "line_id": 5, "iQuantity": -1}),
        (None, {"op": "update", "line_id": 5, "cWhCode": "W01"}),
    ],
)
def test_update_refuses_before_login(head: dict | None, line: dict | None) -> None:
    body = _auth(type=_KIND, id=3, head=head)
    if line is not None:
        body["lines"] = [line]
    with pytest.raises(ValidationError):
        CoUpdateIn.model_validate(body)


def test_order_generates_from_quote() -> None:
    whole = CoGenerateIn.model_validate(_auth(type="sale_order", id=3, source_type=_KIND, head={"dDate": "2026-10-01"}))
    assert (whole.source_type, whole.lines) == (_KIND, None)
    lines = [{"source_line_id": 5, "quantity": 1, "dPreDate": "2026-10-05", "cDefine22": "x"}]
    picked = CoGenerateIn.model_validate(_auth(type="sale_order", id=3, lines=lines))
    assert picked.lines == lines
    for head, line in (
        ({"cCusCode": "C900001"}, None),
        ({"dPreDateBT": "2026/10/05"}, None),
        ({}, {"source_line_id": 5, "quantity": 1, "cWhCode": "W01"}),
        ({}, {"source_line_id": 5}),
    ):
        body = _auth(type="sale_order", id=3, source_type=_KIND, head=head)
        if line is not None:
            body["lines"] = [line]
        with pytest.raises(ValidationError):
            CoGenerateIn.model_validate(body)


def test_routes_reach_the_bridge() -> None:
    fake = FakeBridge()
    client = _client(fake)
    calls = (
        ("create", _auth(type=_KIND, head=_HEAD, lines=[_LINE])),
        ("update", _auth(type=_KIND, id=3, lines=[{"op": "update", "line_id": 5, "iQuantity": 4}])),
        ("verify", _auth(type=_KIND, id=3, action="verify")),
        ("delete", _auth(type=_KIND, id=3)),
        ("load", _auth(type=_KIND, id=3)),
        ("list", _auth(type=_KIND, keys_only=True)),
        ("generate", _auth(type="sale_order", id=3, source_type=_KIND)),
    )
    for route, body in calls:
        response = client.post("/v1/co/vouchers/" + route, json=body)
        assert response.status_code == 200, (route, response.text)
    assert [call[0] for call in fake.calls] == ["/v1/vouchers/" + route for route, _ in calls]
    closed = client.post("/v1/co/vouchers/close", json=_auth(type=_KIND, id=3, action="close"))
    assert closed.status_code == 400, closed.text
