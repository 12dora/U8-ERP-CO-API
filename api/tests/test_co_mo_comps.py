"""生产订单修改行上的 components（子件增删改）：请求校验、转发原样、响应里每行的 components。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client

_KIND = "production_order"
_UPDATE = "/v1/co/vouchers/update"
_ADD = {"op": "add", "inv_code": "I900001", "qty": 2, "wh_code": "01", "comp_scrap": 1.5, "wip_type": 3, "remark": "说明"}
_UPD = {"op": "update", "allocate_id": 1000000021, "inv_code": "I900002", "qty": 3, "start_dem_date": "2026-10-01"}
_DEL = {"op": "delete", "allocate_id": 1000000022}


def _line(*items: dict, **extra: object) -> dict:
    return dict({"op": "update", "line_id": 1000000012, "components": list(items)}, **extra)


def _body(lines: list[dict], head: dict | None = None) -> dict:
    body = _auth(type=_KIND, id=1000000011, lines=lines)
    if head is not None:
        body["head"] = head
    return body


class _CompBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if self.error is not None:
            raise self.error
        comps = [
            {"allocate_id": 1000000031, "sort_seq": 30, "inv_code": "I900001", "qty": 2, "op": "add"},
            {"allocate_id": 1000000022, "sort_seq": 20, "inv_code": "I900003", "qty": 5, "op": "delete"},
        ]
        line = {"line_id": 1000000012, "sort_seq": 1, "inv_code": "P001", "qty": 2, "status": 1, "allocates": 3, "components": comps}
        return {"ok": True, "type": payload["type"], "id": payload["id"], "code": "MO0001",
                "state": {"verified": False, "verifier": "", "verified_at": ""}, "lines": 1, "allocates": 3,
                "details": [line], "changed": 1}


def test_components_forwarded_and_returned() -> None:
    fake = _CompBridge()
    lines = [_line(dict(_ADD), dict(_UPD), dict(_DEL))]
    done = _client(fake).post(_UPDATE, json=_body(lines))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"] == lines
    comps = done.json()["details"][0]["components"]
    assert [c["op"] for c in comps] == ["add", "delete"]
    assert comps[0]["allocate_id"] == 1000000031


def test_components_accept_base_pair_and_sort_seq() -> None:
    fake = _CompBridge()
    item = dict(_ADD, sort_seq=40, base_qty_n=1, base_qty_d=2)
    done = _client(fake).post(_UPDATE, json=_body([_line(item)]))
    assert done.status_code == 200, done.text


@pytest.mark.parametrize(
    "lines",
    [
        [_line()],
        [_line(dict(_ADD), qty=2)],
        [_line(dict(_UPD)), {"op": "update", "line_id": 1000000013, "qty": 2}],
        [_line({"op": "add", "qty": 1})],
        [_line({"op": "add", "inv_code": "I900001"})],
        [_line(dict(_ADD, base_qty_n=1))],
        [_line(dict(_ADD, start_dem_date="2026-10-01"))],
        [_line(dict(_ADD, sort_seq=0))],
        [_line({"op": "update", "allocate_id": 1000000021})],
        [_line({"op": "update", "allocate_id": 1000000021, "inv_code": "I900002"})],
        [_line({"op": "update", "qty": 1})],
        [_line(dict(_UPD, allocate_id="1000000021"))],
        [_line(dict(_UPD, qty=0))],
        [_line(dict(_UPD, comp_scrap=100))],
        [_line(dict(_UPD, wip_type=6))],
        [_line(dict(_ADD, wip_type=5))],
        [_line(dict(_UPD, wh_code=""))],
        [_line(dict(_UPD, start_dem_date="2026-10-02", end_dem_date="2026-10-01"))],
        [_line(dict(_DEL, qty=1))],
        [_line({"op": "replace", "allocate_id": 1})],
        [_line(dict(_DEL), dict(_DEL))],
        [_line(*[dict(_ADD) for _ in range(201)])],
    ],
)
def test_components_rejected_before_the_bridge(lines: list[dict]) -> None:
    fake = _CompBridge()
    denied = _client(fake).post(_UPDATE, json=_body(lines))
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


def test_components_refuse_head_remark() -> None:
    fake = _CompBridge()
    denied = _client(fake).post(_UPDATE, json=_body([_line(dict(_DEL))], {"remark": "说明"}))
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []
