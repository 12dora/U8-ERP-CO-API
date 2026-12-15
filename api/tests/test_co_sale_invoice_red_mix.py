"""销售发票蓝红混开（source_type=dispatch）与多来源红字发票（source_type=sale_return）的校验与转发。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_bridge import to_api_error
from u8co_api.co_gen_sale_invoice import check_invoice_net
from u8co_api.errors import default_hint, is_retryable

_GEN = "/v1/co/vouchers/generate"
_DEL = "/v1/co/vouchers/delete"
_HEAD = {
    "cVouchType": "26",
    "dDate": "2026-09-28",
    "cMemo": "文本A",
    "cDefine10": "DEMO-001",
    "cDefine11": "文本B",
    "chdefine1": "文本A",
    "chdefine2": "文本B",
}


_FLAG_ENV = "U8CO_ALLOW_MIXED_RETURN_INVOICES"


def _mixed_sources(blue_qty: float = 33, red_qty: float = -15, **extra) -> list[dict]:
    blue = {"source_line_id": 11, "quantity": blue_qty, "cbdefine5": "文本A"}
    red = {"source_line_id": 21, "quantity": red_qty, "cbdefine5": "文本B"}
    if "blue_sum" in extra:
        blue["isum"] = extra["blue_sum"]
    if "red_sum" in extra:
        red["isum"] = extra["red_sum"]
    return [{"id": 801, "lines": [blue]}, {"id": 802, "lines": [red]}]


def test_flag_off_rejects_negative_quantity_as_before(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv(_FLAG_ENV, raising=False)
    fake = FakeBridge()
    client = _client(fake)
    cases = (
        _auth(type="sale_invoice", id=802, lines=[{"source_line_id": 21, "quantity": -15}]),
        _auth(type="sale_invoice", sources=_mixed_sources()),
    )
    for body in cases:
        denied = client.post(_GEN, json=body)
        assert denied.status_code == 400, denied.text
        err = denied.json()["error"]
        assert err["code"] == "bad_request"
        assert err["message"] == "请求参数无效"  # 与上线前同一响应(开关关闭时负数量在入参校验即拒)
    assert fake.calls == []


def test_flag_off_keeps_positive_tiny_quantity_behaviour(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv(_FLAG_ENV, raising=False)
    fake = FakeBridge()
    client = _client(fake)
    single = _auth(type="sale_invoice", id=801, lines=[{"source_line_id": 11, "quantity": 0.0000004}])
    multi = _auth(type="sale_invoice", sources=[{"id": 801, "lines": [{"source_line_id": 11, "quantity": 0.0000004}]}])
    assert client.post(_GEN, json=single).status_code == 200
    assert client.post(_GEN, json=multi).status_code == 200
    assert len(fake.calls) == 2


def test_flag_off_rejects_red_return_multi_sources_as_before(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv(_FLAG_ENV, raising=False)
    fake = FakeBridge()
    body = _auth(
        type="sale_invoice",
        source_type="sale_return",
        sources=[{"id": 901, "lines": [{"source_line_id": 31, "quantity": 5}]}],
    )
    denied = _client(fake).post(_GEN, json=body)
    assert denied.status_code == 400, denied.text
    err = denied.json()["error"]
    assert err["code"] == "bad_request"
    assert err["message"] == "请求参数无效"  # 与上线前同一响应
    assert fake.calls == []


def test_mixed_blue_invoice_passes_through_without_isum(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    sources = _mixed_sources()
    body = _auth(type="sale_invoice", head=_HEAD, sources=sources)
    ok = _client(fake).post(_GEN, json=body)
    assert ok.status_code == 200, ok.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/generate"
    assert payload["head"] == _HEAD
    assert payload["sources"] == sources


def test_mixed_blue_invoice_passes_through_with_signed_isum(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    sources = _mixed_sources(blue_sum=379.5, red_sum=-172.5)
    body = _auth(type="sale_invoice", source_type="dispatch", head=_HEAD, sources=sources)
    ok = _client(fake).post(_GEN, json=body)
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["sources"] == sources


def test_mixed_blue_rejects_red_only_via_dispatch_route(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    cases = (
        _auth(type="sale_invoice", id=802, lines=[{"source_line_id": 21, "quantity": -15}]),
        _auth(type="sale_invoice", sources=[{"id": 802, "lines": [{"source_line_id": 21, "quantity": -15}]}]),
    )
    client = _client(fake)
    for body in cases:
        denied = client.post(_GEN, json=body)
        assert denied.status_code == 400, denied.text
        assert denied.json()["error"]["code"] == "red_only_not_allowed"
    assert fake.calls == []


@pytest.mark.parametrize(
    "sources",
    [
        _mixed_sources(blue_qty=15, red_qty=-15),
        _mixed_sources(blue_qty=10, red_qty=-15),
        _mixed_sources(blue_qty=20, red_qty=-10, blue_sum=100, red_sum=-100),
        _mixed_sources(blue_qty=20, red_qty=-10, blue_sum=100, red_sum=-120),
    ],
)
def test_mixed_blue_rejects_non_positive_net(monkeypatch: pytest.MonkeyPatch, sources: list[dict]) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    denied = _client(fake).post(_GEN, json=_auth(type="sale_invoice", sources=sources))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "net_not_positive"
    assert fake.calls == []


@pytest.mark.parametrize(
    ("sources", "field"),
    [
        (_mixed_sources(blue_sum=379.5, red_sum=172.5), "sources.1.lines.0.isum"),
        (_mixed_sources(blue_sum=379.5, red_sum=0), "sources.1.lines.0.isum"),
        (_mixed_sources(blue_sum=379.5, red_sum=-1.005), "sources.1.lines.0.isum"),
        (_mixed_sources(blue_sum=-379.5, red_sum=-172.5), "sources.0.lines.0.isum"),
    ],
)
def test_mixed_blue_rejects_isum_sign_mismatch_and_decimals(
    monkeypatch: pytest.MonkeyPatch, sources: list[dict], field: str
) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    denied = _client(fake).post(_GEN, json=_auth(type="sale_invoice", sources=sources))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert denied.json()["error"]["field"] == field
    assert fake.calls == []


def test_pure_blue_invoice_skips_mixed_net_check() -> None:
    check_invoice_net([{"source_line_id": 11, "quantity": 10, "isum": 0}])
    fake = FakeBridge()
    single = _auth(type="sale_invoice", id=801, lines=[{"source_line_id": 11, "quantity": 10}])
    multi = _auth(
        type="sale_invoice",
        sources=[
            {"id": 801, "lines": [{"source_line_id": 11, "quantity": 10}]},
            {"id": 803, "lines": [{"source_line_id": 12, "quantity": 5}]},
        ],
    )
    client = _client(fake)
    assert client.post(_GEN, json=single).status_code == 200
    assert client.post(_GEN, json=multi).status_code == 200
    assert len(fake.calls) == 2


def test_mixed_blue_rejects_zero_and_sub_precision_quantity(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    client = _client(fake)
    for bad_qty in (0, -0.0000004, 0.0000004):
        denied = client.post(_GEN, json=_auth(type="sale_invoice", sources=_mixed_sources(red_qty=bad_qty)))
        assert denied.status_code == 400, denied.text
        assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []
    ok = client.post(_GEN, json=_auth(type="sale_invoice", sources=_mixed_sources(blue_qty=1, red_qty=-0.000001)))
    assert ok.status_code == 200, ok.text


def test_single_source_red_return_without_extra_keeps_old_shape() -> None:
    fake = FakeBridge()
    body = _auth(
        type="sale_invoice",
        source_type="sale_return",
        id=901,
        head={"cVouchType": "26", "cMemo": "文本A", "cDefine10": "DEMO-001"},
        lines=[{"source_line_id": 31, "quantity": 5}],
    )
    ok = _client(fake).post(_GEN, json=body)
    assert ok.status_code == 200, ok.text
    sent = fake.calls[0][1]
    assert sent["id"] == 901 and sent["source_type"] == "sale_return"


@pytest.mark.parametrize(
    ("bridge_status", "code", "want_status"),
    [
        (400, "return_not_billable", 400),
        (400, "quantity_sign_mismatch", 400),
        (400, "red_only_not_allowed", 400),
        (400, "net_not_positive", 400),
        (409, "state_mismatch", 409),
    ],
)
def test_bridge_mixed_error_codes_map_cleanly(bridge_status: int, code: str, want_status: int) -> None:
    err = to_api_error(bridge_status, {"ok": False, "code": code, "message": "示例说明"})
    assert err.status == want_status
    assert err.code == code
    assert err.retry_after is None
    assert not is_retryable(err.code)
    assert default_hint(err.status, err.code) is not None


def test_red_return_multi_sources_passes_through(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    sources = [
        {"id": 901, "lines": [{"source_line_id": 31, "quantity": 10, "cbdefine5": "文本A"}]},
        {"id": 902, "lines": [{"source_line_id": 32, "quantity": 5.5, "cMemo": "文本B", "cbdefine5": "文本B"}]},
    ]
    body = _auth(type="sale_invoice", source_type="sale_return", head=_HEAD, sources=sources)
    ok = _client(fake).post(_GEN, json=body)
    assert ok.status_code == 200, ok.text
    sent = fake.calls[0][1]
    assert sent["source_type"] == "sale_return"
    assert sent["head"] == _HEAD
    assert sent["sources"] == sources


@pytest.mark.parametrize(
    "body",
    [
        _auth(type="sale_invoice", source_type="sale_return", sources=[{"id": 901, "lines": [{"source_line_id": 31, "quantity": -5}]}]),
        _auth(type="sale_invoice", source_type="sale_return", sources=[{"id": 901, "lines": [{"source_line_id": 31, "quantity": 5, "isum": 50}]}]),
        _auth(type="sale_invoice", source_type="sale_return", head={"chdefine0": "x"}, sources=[{"id": 901, "lines": [{"source_line_id": 31, "quantity": 5}]}]),
        _auth(type="sale_invoice", source_type="sale_return", sources=[{"id": 901, "lines": [{"source_line_id": 31, "quantity": 5, "cbdefine07": "x"}]}]),
        _auth(
            type="sale_invoice",
            source_type="sale_return",
            sources=[
                {"id": 901, "lines": [{"source_line_id": 31, "quantity": 5}]},
                {"id": 901, "lines": [{"source_line_id": 32, "quantity": 5}]},
            ],
        ),
        _auth(
            type="sale_invoice",
            source_type="sale_return",
            sources=[
                {"id": 901, "lines": [{"source_line_id": 31, "quantity": 5}]},
                {"id": 902, "lines": [{"source_line_id": 31, "quantity": 5}]},
            ],
        ),
        _auth(type="sale_invoice", source_type="sale_invoice", sources=[{"id": 901, "lines": [{"source_line_id": 31, "quantity": 5}]}]),
    ],
)
def test_red_return_sources_rejects_invalid_requests(monkeypatch: pytest.MonkeyPatch, body: dict) -> None:
    monkeypatch.setenv(_FLAG_ENV, "true")
    fake = FakeBridge()
    denied = _client(fake).post(_GEN, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_sale_invoice_delete_route_forwards() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(_DEL, json=_auth(type="sale_invoice", id=1000421))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0] == ("/v1/vouchers/delete", {**fake.calls[0][1], "type": "sale_invoice", "id": 1000421})
