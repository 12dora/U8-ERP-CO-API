"""红字销售出库参照退货单（sale_out ← sale_return）的生单校验与转发。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_gen_sale_out import check_sale_out
from u8co_api.co_gen_source import SOURCES, source_of

_GEN = "/v1/co/vouchers/generate"
_LINES = [
    {"source_line_id": 11, "quantity": 2},
    {"source_line_id": 11, "quantity": 1, "cbatch": "B1", "cposition": "P1"},
]


def _red(lines: list | None = None, whole: bool = False, **extra) -> dict:
    body = {"type": "sale_out", "id": 7, "source_type": "sale_return"}
    if not whole:
        body["lines"] = _LINES if lines is None else lines
    body.update(extra)
    return _auth(**body)


_ACCEPTS = (
    _red(),
    _red(whole=True),
    _red(head={"cMemo": "文本A"}),
    _red(lines=[{"source_line_id": 3, "quantity": 0.5, "cBatch": "DEMO-001"}]),
)

_REJECTS = (
    _red(lines=[{"source_line_id": 1, "quantity": -1}]),
    _red(lines=[{"source_line_id": 1, "quantity": 0}]),
    _red(lines=[{"source_line_id": 1, "quantity": 1, "cMemo": "x"}]),
    _red(source_type="purchase_return"),
)


def test_sale_out_sources() -> None:
    assert SOURCES["sale_out"] == ("dispatch", "sale_return")
    assert source_of("sale_out", None) == "dispatch"
    assert source_of("sale_out", "sale_return") == "sale_return"


@pytest.mark.parametrize("body", _ACCEPTS)
def test_red_sale_out_generate_accepts(body: dict) -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_GEN, json=body)
    assert ok.status_code == 200, ok.text
    sent = fake.calls[0][1]
    assert (sent["type"], sent["id"], sent["source_type"]) == ("sale_out", 7, "sale_return")
    assert ("lines" in sent) == ("lines" in body)


@pytest.mark.parametrize("body", _REJECTS)
def test_red_sale_out_generate_rejects_before_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_GEN, json=body)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


def test_sale_out_lines_split_by_lot_dates() -> None:
    line = {"source_line_id": 1, "quantity": 1, "cbatch": "B1", "dmadedate": "2026-01-01", "dvdate": "2026-02-01"}
    check_sale_out([line, {**line, "dmadedate": "2026-03-01", "dvdate": "2026-04-01"}])
    with pytest.raises(ValueError):
        check_sale_out([line, dict(line)])
