"""已审核单据变更 /v1/co/vouchers/change：类型、reason、复用修改的校验、转发给桥的字段、写入分类和 OpenAPI。假桥，不访问网络。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth, _sealed
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_gl_arc import test_gl_arc_forwards_exact_sealed_keys as _forwards
from u8co_api.write_class import classify
from u8co_api.write_operation_ids import operations_of

_PATH = "/v1/co/vouchers/change"
_BRIDGE = "/v1/vouchers/change"
_EDIT = [{"op": "update", "line_id": 7, "iQuantity": 120}, {"op": "delete", "line_id": 8}]


def _body(kind: str = "dispatch", **extra) -> dict:
    body = {"type": kind, "id": 9, "head": {"cMemo": "变更"}, "lines": _EDIT}
    body.update(extra)
    return _auth(**body)


@pytest.mark.parametrize("kind", ["dispatch", "sale_order", "purchase_order", "arrival"])
def test_change_forwards_exact_keys(kind: str) -> None:
    _forwards(_PATH, _BRIDGE, _body(kind), _sealed("type", "id", "head", "lines"))


def test_dispatch_reason_is_trimmed_and_forwarded() -> None:
    fake = FakeBridge()
    done = _client(fake).post(_PATH, json=_body(reason="  客户追加  "))
    assert done.status_code == 200, done.text
    path, sent = fake.calls[-1]
    assert path == _BRIDGE
    assert sent["reason"] == "客户追加"
    assert (sent["type"], sent["id"], sent["lines"]) == ("dispatch", 9, _EDIT)
    body = done.json()
    assert body["ok"] is True and body["state"]["verified"] is True


def test_reason_is_omitted_when_not_given() -> None:
    fake = FakeBridge()
    assert _client(fake).post(_PATH, json=_body("purchase_order")).status_code == 200
    assert "reason" not in fake.calls[-1][1]


@pytest.mark.parametrize(
    "body",
    [
        _body("sale_order", reason="x"),
        _body("purchase_order", reason="x"),
        _body("arrival", reason="x"),
        _body(reason=""),
        _body(reason="   "),
        _body(reason="a" * 121),
        _body(reason="a\nb"),
        _body("sale_invoice"),
        _body("other_in"),
        _body(head=None, lines=None),
        _body(lines=[{"op": "update", "line_id": 7, "DLID": 1}]),
        _body(note="x"),
    ],
)
def test_bad_requests_never_reach_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


def test_reason_max_length_is_accepted() -> None:
    fake = FakeBridge()
    assert _client(fake).post(_PATH, json=_body(reason="a" * 120)).status_code == 200
    # 先去空白再查长度：去空白后 120 字照收。
    assert _client(fake).post(_PATH, json=_body(reason=" " + "a" * 120 + " ")).status_code == 200
    assert fake.calls[-1][1]["reason"] == "a" * 120


def test_change_counts_lines_for_the_policy() -> None:
    info = classify("co:vouchers/change", {"type": "dispatch", "id": 1, "lines": _EDIT})
    assert info is not None and info.lines == len(_EDIT)


def test_write_class_is_its_own_op() -> None:
    info = classify("co:vouchers/change", {"type": "purchase_order", "id": 1})
    assert info is not None and (info.type, info.op) == ("purchase_order", "change")
    assert operations_of("co:vouchers/change", {"type": "purchase_order"}) == ("vouchers/change:purchase_order",)


def test_openapi_lists_the_route() -> None:
    doc = _client(FakeBridge()).get("/v1/openapi.json").json()
    op = doc["paths"][_PATH]["post"]
    assert op["operationId"] == "coVoucherChange"
    assert "已审核" in op["description"]
