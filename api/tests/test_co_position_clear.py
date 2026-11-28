"""取消货位 /v1/co/vouchers/position_clear：请求校验、转发给桥的字段、响应放行、错误码和 OpenAPI。假桥，不访问网络。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth, _sealed
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_gl_arc import test_gl_arc_forwards_exact_sealed_keys as _forwards
from tests.test_co_update_close_gen import _spec
from u8co_api.co_bridge import to_api_error

_PATH = "/v1/co/vouchers/position_clear"
_BRIDGE = "/v1/vouchers/position_clear"
_KINDS = ("purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out")


@pytest.mark.parametrize("kind", _KINDS)
def test_whole_document_is_forwarded(kind: str) -> None:
    _forwards(_PATH, _BRIDGE, _auth(type=kind, id=7), _sealed("type", "id"))


def test_one_line_is_forwarded() -> None:
    _forwards(_PATH, _BRIDGE, _auth(type="other_out", id=7, line_id=11), _sealed("type", "id", "line_id"))


@pytest.mark.parametrize(
    "body",
    (
        _auth(type="transfer", id=7),
        _auth(type="position_adjust", id=7),
        _auth(type="stock_opening", id=7),
        _auth(type="other_out"),
        _auth(type="other_out", id=0),
        _auth(type="other_out", id=7, line_id=0),
        _auth(type="other_out", id=7, line_id="11"),
        _auth(type="other_out", id=7, lines=[11]),
    ),
)
def test_bad_requests_stop_before_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


class _LineBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        return {"ok": True, "type": payload["type"], "id": payload["id"], "code": "0000000001",
                "line_id": payload["line_id"], "cleared": 2}


def test_response_keeps_the_line_and_count() -> None:
    made = _client(_LineBridge()).post(_PATH, json=_auth(type="other_out", id=7, line_id=11))
    assert made.status_code == 200, made.text
    assert made.json() == {"ok": True, "type": "other_out", "id": 7, "code": "0000000001", "line_id": 11,
                           "cleared": 2}


def test_whole_document_response_has_no_line() -> None:
    made = _client(FakeBridge()).post(_PATH, json=_auth(type="other_out", id=7))
    assert made.status_code == 200, made.text
    assert "line_id" not in made.json()


def test_closed_month_stays_a_conflict() -> None:
    error = to_api_error(409, {"code": "period_closed", "message": "库存已结账的月份不能取消货位"})
    assert (error.status, error.code) == (409, "period_closed")


def test_openapi_lists_the_route() -> None:
    spec = _spec()
    operation = spec["paths"][_PATH]["post"]
    assert operation["x-u8co-access"] == "write"
    assert operation["x-u8co-dry-run"] is True
    assert "ST010813" in operation["description"]
    props = spec["components"]["schemas"]["VoucherPositionClearIn"]["properties"]
    assert set(props["type"]["enum"]) == set(_KINDS)
