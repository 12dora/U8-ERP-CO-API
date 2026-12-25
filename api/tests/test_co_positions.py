"""入出库单明细行的 positions（一行多个货位）：形状、合计在 API 层先查，合格的原样转给桥。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_models_positions import POSITION_KINDS

_HEAD = {"cWhCode": "W01", "cRdCode": "11", "cDepCode": "D901"}
_BINS = [{"cposcode": "P1", "iquantity": 2}, {"cposcode": "P2", "iquantity": "3"}]


def _post(op: str, **body: object) -> tuple[FakeBridge, object]:
    fake = FakeBridge()
    return fake, _client(fake).post(f"/v1/co/vouchers/{op}", json=_auth(**body))


@pytest.mark.parametrize("kind", ["other_in", "other_out", "purchase_in", "sale_out", "material_out"])
def test_create_forwards_positions(kind: str) -> None:
    lines = [{"cInvCode": "I0001", "iQuantity": 5, "positions": _BINS}, {"cInvCode": "I0002", "iQuantity": 1, "cPosition": "P1"}]
    fake, done = _post("create", type=kind, head=dict(_HEAD), lines=lines)
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"] == lines


@pytest.mark.parametrize("kind", POSITION_KINDS)
def test_update_forwards_positions(kind: str) -> None:
    lines = [{"op": "update", "line_id": 7, "positions": _BINS}]
    fake, done = _post("update", type=kind, id=9, lines=lines)
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"] == lines


@pytest.mark.parametrize(
    ("kind", "source"),
    [
        ("purchase_in", "purchase_order"),
        ("purchase_in", "arrival"),
        ("purchase_in", "qm_incoming_check"),
        ("purchase_in", "purchase_return"),
        ("product_in", "production_order"),
        ("material_out", "production_order"),
        ("sale_out", "dispatch"),
    ],
)
def test_generate_forwards_positions(kind: str, source: str) -> None:
    head = None if kind == "sale_out" else {"cWhCode": "W01", "cRdCode": "11"}
    if kind == "purchase_in":
        head = {"cWhCode": "W01"}
    lines = [{"source_line_id": 3, "quantity": 5, "positions": _BINS}]
    fake, done = _post("generate", type=kind, source_type=source, id=9, head=head, lines=lines)
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"] == lines


@pytest.mark.parametrize(
    ("row", "field"),
    [
        ({"iQuantity": 6, "positions": _BINS}, "lines.0.positions"),
        ({"cPosition": "P1", "positions": _BINS}, "lines.0.positions"),
        ({"iQuantity": 1, "serials": ["S1"], "positions": _BINS[:1]}, "lines.0.positions"),
        ({"positions": []}, "lines.0.positions"),
        ({"positions": ["P1"]}, "lines.0.positions.0"),
        ({"positions": [_BINS[0], {"cposcode": "p1", "iquantity": 1}]}, "lines.0.positions.1.cposcode"),
        ({"positions": [{"cposcode": "P1"}]}, "lines.0.positions.0.iquantity"),
        ({"positions": [{"iquantity": 1}]}, "lines.0.positions.0.cposcode"),
        ({"positions": [{"cposcode": "P1", "iquantity": "1e999999999"}]}, "lines.0.positions.0.iquantity"),
        ({"positions": [{"cposcode": "P1", "iquantity": 1.0000001}]}, "lines.0.positions.0.iquantity"),
        ({"positions": [_BINS[0], {"cposcode": "P2", "iquantity": -1}]}, "lines.0.positions"),
        ({"positions": [_BINS[0], {"cposcode": "P2", "iquantity": 1, "inum": 1}]}, "lines.0.positions"),
        ({"positions": [{"cposcode": "P1", "iquantity": 1, "cmemo": "x"}]}, "lines.0.positions.0.cmemo"),
        ({"positions": [{"cposcode": "P1", "CPosCode": "P2", "iquantity": 5}]}, "lines.0.positions.0.cposcode"),
    ],
)
def test_refuses_bad_positions(row: dict, field: str) -> None:
    line = {"cInvCode": "I0001", "iQuantity": 5, **row}
    fake, done = _post("create", type="other_in", head=dict(_HEAD), lines=[line])
    assert done.status_code == 400, done.text
    assert done.json()["error"]["field"] == field
    assert not fake.calls


@pytest.mark.parametrize(
    ("kind", "source"), [("purchase_in", "purchase_order"), ("material_out", "production_order"), ("product_in", "qm_product_check")]
)
def test_sources_take_positions(kind: str, source: str) -> None:
    head = {"cWhCode": "W01"} if kind == "purchase_in" else {"cWhCode": "W01", "cRdCode": "11"}
    row = {"source_line_id": 3, "quantity": 5, "positions": _BINS}
    sources = [{"id": 8, "lines": [{"source_line_id": 2, "quantity": 1, "cPosition": "P1"}]}, {"id": 9, "lines": [row]}]
    fake, done = _post("generate", type=kind, source_type=source, head=head, sources=sources)
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["sources"] == sources
    sources[1]["lines"] = [{**row, "quantity": 6}]
    fake, done = _post("generate", type=kind, source_type=source, head=head, sources=sources)
    assert (done.status_code, done.json()["error"]["field"]) == (400, "sources.1.lines.0.positions")
    assert not fake.calls


def test_sources_of_other_kinds_refuse_positions() -> None:
    sources = [{"id": 8, "lines": [{"source_line_id": 2, "quantity": 5, "positions": _BINS}]}]
    _, done = _post("generate", type="arrival", source_type="purchase_order", sources=sources)
    assert done.status_code == 400


def test_other_kinds_refuse_positions() -> None:
    line = {"cInvCode": "I0001", "iTVQuantity": 5, "positions": _BINS}
    _, done = _post("create", type="transfer", head={"cOWhCode": "W01", "cIWhCode": "W02"}, lines=[line])
    assert done.status_code == 400
