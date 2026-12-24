"""修改时改单号（vouchers/update，co_edit_code）：未审核的销售出库单 head.ccode、发货单 head.cdlcode、
未复核蓝字销售发票 head.csbvcode。

合法请求原样转给桥（含预演、与别的表头字段同改）；形状不对的 400 且不调桥；别的类型、生单仍按禁用名单拒绝；
桥的 409 code_taken / code_auto_only 原样带 field 转出。编号规则、占用、回读由桥判断。不连接服务器。
"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_bridge import to_api_error
from u8co_api.co_edit_code import KEEP_CODE, KEEP_CODE_HELP, keep_code_rest
from u8co_api.co_models_edit_help import UPDATE_HEAD_HELP

_PATH = "/v1/co/vouchers/update"
_GEN = "/v1/co/vouchers/generate"
_CHANGE = "/v1/co/vouchers/change"


def _update(kind: str, head: dict, **extra) -> dict:
    return _auth(type=kind, id=9, head=head, **extra)


@pytest.mark.parametrize(("kind", "head"), (("sale_out", {"ccode": "DEMO-001"}), ("dispatch", {"cDLCode": "DEMO-002"}),
                                             ("sale_invoice", {"cSBVCode": "DEMO-003"})))
def test_code_alone_is_forwarded(kind: str, head: dict) -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_PATH, json=_update(kind, head))
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/update"
    assert (payload["type"], payload["head"]) == (kind, head)


def test_code_with_other_fields_and_preview_is_forwarded() -> None:
    fake = DryBridge()
    head = {"CCODE": "DEMO-001", "cmemo": "文本A", "chdefine5": 1.5}
    ok = _client(fake).post(_PATH, json=_update("sale_out", head, dry_run=True))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["dry_run"] is True
    assert fake.calls[0][1]["head"] == head


@pytest.mark.parametrize(
    ("kind", "head", "field"),
    (
        ("sale_out", {"ccode": 1001}, "head.ccode"),
        ("sale_out", {"ccode": "  "}, "head.ccode"),
        ("sale_out", {"ccode": "A" * 31}, "head.ccode"),
        ("sale_out", {"ccode": "DEMO 001"}, "head.ccode"),
        ("sale_out", {"ccode": "DEMO|001"}, "head.ccode"),
        ("sale_out", {"ccode": "DEMO-001", "cCode": "DEMO-002"}, "head.ccode"),
        ("dispatch", {"cdlcode": True}, "head.cdlcode"),
        ("sale_invoice", {"csbvcode": 1001}, "head.csbvcode"),
        ("sale_invoice", {"csbvcode": "DEMO|001"}, "head.csbvcode"),
        ("sale_invoice", {"csbvcode": "DEMO-001", "cSBVCode": "DEMO-002"}, "head.csbvcode"),
    ),
)
def test_bad_code_is_rejected_before_bridge(kind: str, head: dict, field: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_update(kind, head))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert (error["code"], error["field"]) == ("bad_request", field)
    assert fake.calls == []


@pytest.mark.parametrize(
    ("kind", "head"),
    (
        ("other_out", {"ccode": "DEMO-001"}),
        ("sale_return", {"cdlcode": "DEMO-001"}),
        ("dispatch", {"ccode": "DEMO-001", "cverifier": "op001"}),
        ("sale_out", {"ccode": "DEMO-001", "chandler": "op001"}),
        ("dispatch", {"csbvcode": "DEMO-001", "cverifier": "op001"}),
        ("sale_invoice", {"csbvcode": "DEMO-001", "cchecker": "op001"}),
    ),
)
def test_other_kinds_and_fields_stay_banned(kind: str, head: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=_update(kind, head))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


def test_generate_still_refuses_the_code() -> None:
    fake = FakeBridge()
    body = _auth(type="dispatch", id=9, head={"cdlcode": "DEMO-001"}, lines=[{"source_line_id": 1, "quantity": 1}])
    denied = _client(fake).post(_GEN, json=body)
    assert denied.status_code == 400, denied.text
    out = _auth(type="sale_out", id=9, head={"ccode": "DEMO-001"})
    assert _client(fake).post(_GEN, json=out).status_code == 400
    invoice = _auth(type="sale_invoice", id=9, head={"csbvcode": "DEMO-001"}, lines=[{"source_line_id": 1, "quantity": 1}])
    assert _client(fake).post(_GEN, json=invoice).status_code == 400
    assert fake.calls == []


@pytest.mark.parametrize(
    ("code", "message"),
    (("code_taken", "销售出库单单号已被别的单据使用：DEMO-001"), ("code_auto_only", "销售出库单的编号规则为完全自动编号，不能指定单号")),
)
def test_bridge_refusals_keep_code_and_field(code: str, message: str) -> None:
    bridge = {"ok": False, "code": code, "message": message, "field": "head.ccode"}
    fake = FakeBridge()
    fake.error = to_api_error(409, bridge)
    denied = _client(fake).post(_PATH, json=_update("sale_out", {"ccode": "DEMO-001"}))
    assert denied.status_code == 409
    wire = denied.json()["error"]
    assert (wire["code"], wire["field"]) == (code, "head.ccode")


def test_rest_keys_and_help() -> None:
    assert KEEP_CODE == {"sale_out": "ccode", "dispatch": "cdlcode", "sale_invoice": "csbvcode"}
    assert keep_code_rest("sale_out", {"cCode": "DEMO-001", "cmemo": "文本A"}) == ["cmemo"]
    assert keep_code_rest("other_out", {"ccode": "DEMO-001"}) == ["ccode"]
    assert keep_code_rest("dispatch", None) == []
    assert "ccode" in KEEP_CODE_HELP and "code_taken" in KEEP_CODE_HELP
    assert "cdlcode" in UPDATE_HEAD_HELP and "csbvcode" in UPDATE_HEAD_HELP


@pytest.mark.parametrize("key", ("cdlcode", "cDLCode", " CDLCODE"))
def test_change_refuses_the_dispatch_code(key: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_CHANGE, json=_auth(type="dispatch", id=9, head={key: "DEMO-001"}))
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert error["field"] == "head.cdlcode"
    assert fake.calls == []
