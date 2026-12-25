"""检验单合并检验（qm_incoming_check / qm_product_check + source_ids）：API 层的形状校验与转发。来源是否可合并由桥查库核对。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth, _sealed
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_gl_arc import test_gl_arc_forwards_exact_sealed_keys as _forwards

_GEN = "/v1/co/vouchers/generate"
_HEAD = {"cCheckPersonCode": "P900001", "project_code": "DEMO-001", "fDtQuantity": 1}


def _merge(ids: list | None = None, head: dict | None = None, **extra) -> dict:
    body = {"type": "qm_product_check", "source_ids": [11, 12] if ids is None else ids}
    body["head"] = _HEAD if head is None else head
    body.update(extra)
    return _auth(**body)


_ACCEPTS = (
    _merge(),
    _merge(source_type="qm_product_inspect"),
    _merge(list(range(1, 21))),
    _merge(head=dict(_HEAD, items=[{"cChkItemCode": "I01", "cChkGuideCode": "G01"}])),
    _merge(lines=[{"quantity": 3, "fDisQuantity": 1}, {"source_line_id": 12, "fConQuantiy": 0.5}]),
    _merge(lines=[{}, {"quantity": 2, "fRegQuantity": 2}]),
    _merge(merge_rules=[8]),
    _merge(head={}),
    _merge(type="qm_incoming_check", source_type="qm_incoming_inspect", merge_rules=[6]),
)

_REJECTS = (
    _merge([11]),
    _merge([11, 11]),
    _merge([11, 0]),
    _merge([11, True]),
    _merge([11, "12"]),
    _merge([11, 12.0]),
    _merge(list(range(1, 22))),
    _merge(head={"cCheckPersonCode": ""}),
    _merge(head={"cCheckPersonCode": "P900001", "cWhCode": "01"}),
    _merge(id=7),
    _merge(lines=[{"quantity": 1}]),
    _merge(lines=[{"quantity": 1}, {"source_line_id": 99}]),
    _merge(lines=[{"quantity": 1, "cWhCode": "01"}, {}]),
    _merge(lines=[{"quantity": 1, "fDisQuantity": 2}, {}]),
    _merge(lines=[{"fConQuantiy": -1}, {}]),
    _merge(lines=[{"quantity": 0}, {}]),
    _merge(source_type="production_order"),
    _merge(type="qm_incoming_check", source_type="qm_product_inspect"),
    _merge(type="qm_incoming_check", merge_rules=["8"]),
    _auth(type="qm_product_inspect", source_ids=[11, 12]),
    _auth(type="product_in", source_ids=[11, 12]),
    _merge(merge_rules=["3"]),
    _merge(merge_rules=["9"]),
    _merge(merge_rules=["0", 0]),
    _merge(merge_rules=["0", 1]),
    _merge(merge_rules=[]),
    _auth(type="qm_product_check", id=7, head=_HEAD, lines=[{"source_line_id": 1, "quantity": 1}], merge_rules=["0"]),
)


@pytest.mark.parametrize("body", _ACCEPTS)
def test_qm_merge_accepts(body: dict) -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_GEN, json=body)
    assert ok.status_code == 200, ok.text
    sent = fake.calls[0][1]
    assert sent["source_ids"] == body["source_ids"]
    assert "id" not in sent


@pytest.mark.parametrize("body", _REJECTS)
def test_qm_merge_rejects_before_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_GEN, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_qm_merge_forwards_exact_keys() -> None:
    _forwards(_GEN, "/v1/vouchers/generate", _merge(), _sealed("type", "source_ids", "head"))


_QTY = {"inspect_code": "DEMO-001", "qualified": 4.0, "concession": 0.0, "stocked": 1.0, "remaining": 3.0, "done": False}
_LEFT = {"unqualified": 1.0, "reject_remaining": 1.0}
_PRODUCT = {"source_line_id": 31, "mo_code": "DEMO-002", "mo_seq": 1, "mo_detail_id": 41, **_QTY, **_LEFT}
_INCOMING = {"source_line_id": 31, "arrival_code": "DEMO-003", "arrival_line_id": 41, **_QTY, **_LEFT}
_STATE = {"verified": False, "verifier": "", "verified_at": ""}


class _Answers(FakeBridge):
    def __init__(self, body: dict) -> None:
        super().__init__()
        self.body = body

    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        return self.body


@pytest.mark.parametrize(("kind", "row"), [("qm_product_check", _PRODUCT), ("qm_incoming_check", _INCOMING)])
def test_merge_sources_of_a_loaded_check(kind: str, row: dict) -> None:
    masked = dict(row, qualified=None, remaining=None)
    body = {"ok": True, "type": kind, "id": 7, "code": "DEMO-004", "head": {}, "lines": [], "state": _STATE}
    fake = _Answers(dict(body, merge_sources=[row, masked], masked_fields=["qualified", "remaining"]))
    out = _client(fake).post("/v1/co/vouchers/load", json=_auth(type=kind, id=7))
    assert out.status_code == 200, out.text
    assert out.json()["merge_sources"] == [row, {key: value for key, value in masked.items() if value is not None}]
    assert out.json()["masked_fields"] == ["qualified", "remaining"]


@pytest.mark.parametrize(("kind", "row"), [("qm_product_reject", _PRODUCT), ("qm_incoming_reject", _INCOMING)])
def test_merge_sources_of_a_generated_reject(kind: str, row: dict) -> None:
    body = {"ok": True, "type": kind, "id": 8, "code": "QC-0001", "state": _STATE, "lines": 1}
    body.update(source_type=kind.replace("reject", "check"), source_id=7, merge_sources=[dict(row, reject_remaining=0.0)])
    line = {"source_line_id": 31, "quantity": 1, "cScrapDisCode": "Sys01", "cReasonCode": "01"}
    out = _client(_Answers(body)).post(_GEN, json=_auth(type=kind, id=7, lines=[line]))
    assert out.status_code == 200, out.text
    assert out.json()["merge_sources"] == [dict(row, reject_remaining=0.0)]
