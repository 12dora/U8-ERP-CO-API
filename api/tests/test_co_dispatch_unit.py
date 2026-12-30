"""发货单行的销售单位 cunitid：参照订单生单、修改与变更。合法请求原样转给桥，形状不对的 400 且不调桥。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client


@pytest.mark.parametrize("unit", ["02", "", "  "])
def test_dispatch_generate_unit_passes_through(unit: str) -> None:
    fake = FakeBridge()
    client = _client(fake)
    single = _auth(type="dispatch", id=9, lines=[{"source_line_id": 1, "quantity": 1, "cwhcode": "01", "cUnitID": unit}])
    multi = _auth(
        type="dispatch",
        sources=[{"id": 9, "lines": [{"source_line_id": 1, "quantity": 1, "cwhcode": "01", "cunitid": unit}]}],
    )
    for body in (single, multi):
        sent = client.post("/v1/co/vouchers/generate", json=body)
        assert sent.status_code == 200, sent.text
    assert fake.calls[0][1]["lines"][0]["cUnitID"] == unit
    assert fake.calls[1][1]["sources"][0]["lines"][0]["cunitid"] == unit


@pytest.mark.parametrize("bad", [12, True, "U" * 61])
def test_dispatch_generate_rejects_bad_unit(bad: object) -> None:
    fake = FakeBridge()
    client = _client(fake)
    single = _auth(type="dispatch", id=9, lines=[{"source_line_id": 1, "quantity": 1, "cunitid": bad}])
    denied = client.post("/v1/co/vouchers/generate", json=single)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["field"] == "lines.0.cunitid"
    multi = _auth(
        type="dispatch",
        sources=[
            {"id": 8, "lines": [{"source_line_id": 1, "quantity": 1}]},
            {"id": 9, "lines": [{"source_line_id": 2, "quantity": 1, "cunitid": bad}]},
        ],
    )
    denied_multi = client.post("/v1/co/vouchers/generate", json=multi)
    assert denied_multi.status_code == 400, denied_multi.text
    assert denied_multi.json()["error"]["field"] == "sources.1.lines.0.cunitid"
    assert fake.calls == []


def test_dispatch_update_unit_passes_and_rejects_bad() -> None:
    fake = FakeBridge()
    client = _client(fake)
    lines = [
        {"op": "update", "line_id": 5, "cunitid": "02"},
        {"op": "add", "source_line_id": 12, "iquantity": 2, "cwhcode": "01", "cUnitID": "03"},
    ]
    for path in ("/v1/co/vouchers/update", "/v1/co/vouchers/change"):
        ok = client.post(path, json=_auth(type="dispatch", id=9, lines=lines))
        assert ok.status_code == 200, ok.text
        assert fake.calls[-1][1]["lines"] == lines
    # 空白 cunitid 与其它字段同传允许；单独传空白 cunitid 等同空修改行，按 400 拒绝。
    with_memo = [{"op": "update", "line_id": 5, "cunitid": "  ", "cmemo": "文本A"}]
    ok_memo = client.post("/v1/co/vouchers/update", json=_auth(type="dispatch", id=9, lines=with_memo))
    assert ok_memo.status_code == 200, ok_memo.text
    fake.calls.clear()
    for path in ("/v1/co/vouchers/update", "/v1/co/vouchers/change"):
        for blank in ("", "   "):
            empty = client.post(path, json=_auth(type="dispatch", id=9, lines=[{"op": "update", "line_id": 5, "cUnitID": blank}]))
            assert empty.status_code == 400, empty.text
            assert empty.json()["error"]["code"] == "bad_request"
    for bad_lines, field in (
        ([{"op": "update", "line_id": 5, "cunitid": 99}], "lines.0.cunitid"),
        ([{"op": "add", "source_line_id": 12, "iquantity": 2, "cwhcode": "01", "cunitid": "U" * 61}], "lines.0.cunitid"),
    ):
        denied = client.post("/v1/co/vouchers/update", json=_auth(type="dispatch", id=9, lines=bad_lines))
        assert denied.status_code == 400, denied.text
        assert denied.json()["error"]["field"] == field
    assert fake.calls == []
