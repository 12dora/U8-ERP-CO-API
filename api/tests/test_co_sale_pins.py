"""销售订单新增 / 修改、发货单参照订单生单、蓝字发票参照发货单的落库核对字段（co_sale_pins）。

合法请求原样转给桥，形状不对的 400 且不调桥。
"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_gen_red_sale import check_red_sale_invoice
from u8co_api.co_gen_sale_invoice import check_invoice_lines
from u8co_api.co_gen_sources import CoGenSource, check_gen_sources
from u8co_api.co_sale_pins import (
    check_dispatch_gen_pins,
    check_invoice_head_pins,
    check_invoice_line_pins,
    check_sale_order_pins,
)

_SO_HEAD = {
    "ccuscode": "C900001",
    "cstcode": "01",
    "ddate": "2026-09-27",
    "cgatheringplan": "A01",
    "cAddCode": "D01",
    "cdefine1": "文本A",
    "cdefine9": "DEMO-001",
}
_SO_LINE = {
    "cinvcode": "A01",
    "iquantity": 10,
    "inum": 2,
    "cunitid": "02",
    "cwhcode": "01",
    "cbdefine5": "文本A",
    "cbdefine7": 1.5,
}
_GEN_HEAD = {
    "caddcode": "D01",
    "cdefine1": "文本A",
    "chdefine1": "DEMO-001",
    "chdefine3": 1.5,
    "chdefine4": "x",
    "chdefine12": "文本B",
}
_GEN_LINE = [{"source_line_id": 1, "quantity": 1, "cwhcode": "01"}]
_INV_LINE = [{"source_line_id": 1, "quantity": 1, "cbdefine4": "文本A"}]


def _create(head: dict, line: dict) -> dict:
    return _auth(type="sale_order", head=head, lines=[line])


def test_sale_order_create_passes_pins_through() -> None:
    fake = FakeBridge()
    client = _client(fake)
    sent = client.post("/v1/co/vouchers/create", json=_create(_SO_HEAD, _SO_LINE))
    assert sent.status_code == 200, sent.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/create"
    assert payload["head"] == _SO_HEAD
    assert payload["lines"] == [_SO_LINE]


def test_sale_order_inum_exponent_goes_to_bridge() -> None:
    fake = FakeBridge()
    client = _client(fake)
    line = {**_SO_LINE, "inum": "1E+01"}
    sent = client.post("/v1/co/vouchers/create", json=_create(_SO_HEAD, line))
    assert sent.status_code == 200, sent.text
    assert fake.calls[0][1]["lines"] == [line]


def test_sale_order_update_passes_pins_through() -> None:
    fake = FakeBridge()
    client = _client(fake)
    lines = [
        {"op": "update", "line_id": 5, "cbdefine5": "", "cwhcode": "02"},
        {"op": "add", "cinvcode": "A02", "iquantity": 1, "inum": "0.5", "cbdefine5": 3, "cbdefine7": "DEMO-001"},
        {"op": "delete", "line_id": 6},
    ]
    head = {"cgatheringplan": "", "caddcode": "D02", "cdefine9": "文本A"}
    body = _auth(type="sale_order", id=9, head=head, lines=lines)
    sent = client.post("/v1/co/vouchers/update", json=body)
    assert sent.status_code == 200, sent.text
    _path, payload = fake.calls[0]
    assert payload["head"] == head
    assert payload["lines"] == lines


def test_dispatch_generate_passes_pins_through() -> None:
    fake = FakeBridge()
    client = _client(fake)
    body = _auth(type="dispatch", id=9, head=_GEN_HEAD, lines=_GEN_LINE)
    sent = client.post("/v1/co/vouchers/generate", json=body)
    assert sent.status_code == 200, sent.text
    path, payload = fake.calls[0]
    assert path == "/v1/vouchers/generate"
    assert payload["head"] == _GEN_HEAD


def test_blue_invoice_passes_line_pins_through() -> None:
    fake = FakeBridge()
    client = _client(fake)
    body = _auth(type="sale_invoice", id=9, lines=_INV_LINE)
    sent = client.post("/v1/co/vouchers/generate", json=body)
    assert sent.status_code == 200, sent.text
    assert fake.calls[0][1]["lines"] == _INV_LINE


def test_blue_invoice_sources_pass_line_pins_through() -> None:
    fake = FakeBridge()
    client = _client(fake)
    sources = [
        {"id": 1, "lines": [{"source_line_id": 1, "quantity": 1, "cbdefine4": "文本A"}]},
        {"id": 2, "lines": [{"source_line_id": 2, "quantity": 1}]},
    ]
    body = _auth(type="sale_invoice", sources=sources)
    sent = client.post("/v1/co/vouchers/generate", json=body)
    assert sent.status_code == 200, sent.text
    assert fake.calls[0][1]["sources"] == sources


def test_null_pin_values_are_accepted() -> None:
    check_sale_order_pins(
        {**_SO_HEAD, "cdefine1": None, "caddcode": None},
        [{**_SO_LINE, "cbdefine5": None, "inum": None}],
    )
    check_sale_order_pins(
        {"cdefine9": None, "cgatheringplan": None},
        [{"op": "update", "line_id": 5, "cbdefine5": None, "cwhcode": None}],
        edit=True,
    )
    check_dispatch_gen_pins({**_GEN_HEAD, "chdefine1": None, "cdefine1": None, "caddcode": None})
    check_invoice_line_pins({"source_line_id": 1, "quantity": 1, "cbdefine4": None}, "lines.0")
    check_invoice_lines("sale_invoice", "dispatch", [{"source_line_id": 1, "quantity": 1, "cbdefine4": None}])


def test_red_flush_invoice_rejects_line_pins() -> None:
    fake = FakeBridge()
    client = _client(fake)
    body = _auth(
        type="sale_invoice",
        id=9,
        source_type="sale_invoice",
        lines=[{"source_line_id": 1, "quantity": 1, "cbdefine4": "文本A"}],
    )
    denied = client.post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_red_return_invoice_passes_head_and_line_pins_through() -> None:
    fake = FakeBridge()
    client = _client(fake)
    head = {"chdefine1": "文本A", "chdefine2": "文本B", "cdefine10": "DEMO-001", "cmemo": "文本A"}
    lines = [{"source_line_id": 1, "quantity": 2, "cbdefine5": "文本A"}]
    body = _auth(type="sale_invoice", id=9, source_type="sale_return", head=head, lines=lines)
    sent = client.post("/v1/co/vouchers/generate", json=body)
    assert sent.status_code == 200, sent.text
    assert fake.calls[0][1]["head"] == head
    assert fake.calls[0][1]["lines"] == lines


_REJECTS = (
    ("/v1/co/vouchers/create", _create({**_SO_HEAD, "caddcode": 12}, _SO_LINE), "head.caddcode"),
    ("/v1/co/vouchers/create", _create({**_SO_HEAD, "cgatheringplan": "  "}, _SO_LINE), "head.cgatheringplan"),
    ("/v1/co/vouchers/create", _create({**_SO_HEAD, "cgatheringplan": "A" * 61}, _SO_LINE), "head.cgatheringplan"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "cwhcode": True}), "lines.0.cwhcode"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "cunitid": ""}), "lines.0.cunitid"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "inum": 0}), "lines.0.inum"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "inum": "两件"}), "lines.0.inum"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "inum": True}), "lines.0.inum"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "cbdefine5": "型" * 121}), "lines.0.cbdefine5"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "CBDEFINE5": False}), "lines.0.cbdefine5"),
    ("/v1/co/vouchers/create", _create({**_SO_HEAD, "cdefine17": "文本A"}, _SO_LINE), "head.cdefine17"),
    ("/v1/co/vouchers/create", _create(_SO_HEAD, {**_SO_LINE, "cbdefine07": "文本A"}), "lines.0.cbdefine07"),
    (
        "/v1/co/vouchers/update",
        _auth(type="sale_order", id=9, lines=[{"op": "update", "line_id": 5, "cwhcode": 1}]),
        "lines.0.cwhcode",
    ),
    (
        "/v1/co/vouchers/generate",
        _auth(type="dispatch", id=9, head={"caddcode": ""}, lines=_GEN_LINE),
        "head.caddcode",
    ),
    (
        "/v1/co/vouchers/generate",
        _auth(type="dispatch", id=9, head={"chdefine2": True}, lines=_GEN_LINE),
        "head.chdefine2",
    ),
    (
        "/v1/co/vouchers/generate",
        _auth(type="dispatch", id=9, head={"chdefine4": "长" * 121}, lines=_GEN_LINE),
        "head.chdefine4",
    ),
    (
        "/v1/co/vouchers/generate",
        _auth(type="dispatch", id=9, head={"chdefine0": "文本A"}, lines=_GEN_LINE),
        "head.chdefine0",
    ),
    (
        "/v1/co/vouchers/generate",
        _auth(type="dispatch", id=9, head={"chdefine07": "文本A"}, lines=_GEN_LINE),
        "head.chdefine07",
    ),
)


@pytest.mark.parametrize(("path", "body", "field"), _REJECTS)
def test_bad_pin_shape_is_rejected_before_bridge(path: str, body: dict, field: str) -> None:
    fake = FakeBridge()
    client = _client(fake)
    denied = client.post(path, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []
    if path.endswith("/generate"):
        with pytest.raises(ValueError, match=field.replace(".", r"\.")):
            check_dispatch_gen_pins(body.get("head"))
        return
    with pytest.raises(ValueError, match=field.replace(".", r"\.")):
        check_sale_order_pins(body.get("head"), body.get("lines"), edit=path.endswith("/update"))


def test_delete_rows_are_not_checked() -> None:
    fake = FakeBridge()
    client = _client(fake)
    body = _auth(type="sale_order", id=9, lines=[{"op": "delete", "line_id": 6}])
    assert client.post("/v1/co/vouchers/update", json=body).status_code == 200


def test_messages_name_the_rule() -> None:
    with pytest.raises(ValueError, match="必须是字符串编码"):
        check_sale_order_pins({"caddcode": 1}, None)
    with pytest.raises(ValueError, match="不能为空"):
        check_sale_order_pins(None, [{"cwhcode": " "}])
    with pytest.raises(ValueError, match="大于 0"):
        check_sale_order_pins(None, [{"op": "add", "inum": -1}], edit=True)
    with pytest.raises(ValueError, match="最多 120"):
        check_dispatch_gen_pins({"chdefine1": "x" * 121})
    with pytest.raises(ValueError, match="不是有效的自定义项"):
        check_sale_order_pins({"cdefine17": "文本A"}, None)
    with pytest.raises(ValueError, match="不是有效的自定义项"):
        check_dispatch_gen_pins({"chdefine0": "文本A"})
    with pytest.raises(ValueError, match="不是有效的自定义项"):
        check_dispatch_gen_pins({"chdefine07": 1.5})
    with pytest.raises(ValueError, match=r"lines\.0\.cbdefine0 不是有效的自定义项"):
        check_invoice_line_pins({"cbdefine0": "文本A"}, "lines.0")
    # 修改时空串是清空；不是约定字段的键不归这里管。null 与省略相同。
    check_sale_order_pins({"caddcode": ""}, [{"op": "update", "line_id": 1, "cwhcode": ""}], edit=True)
    check_sale_order_pins({"cmemo": 1, "inum": "x"}, [{"cmemo": True}])
    check_sale_order_pins({"cdefine9": "文本A"}, [{"cbdefine7": "DEMO-001"}])
    check_sale_order_pins({"cdefine1": None}, [{"cbdefine5": None, "inum": None}])
    check_dispatch_gen_pins(None)
    check_dispatch_gen_pins({"chdefine12": 1.5, "cdefine9": "DEMO-001"})
    check_dispatch_gen_pins({"chdefine1": None, "cdefine1": None})
    check_invoice_line_pins({"cbdefine4": "文本A"}, "lines.0")
    check_invoice_line_pins({"cbdefine4": None}, "lines.0")


_INV_BAD_KEYS = ("cbdefine0", "cbdefine07", "cbdefine100")


def _inv_line(**pins: object) -> list[dict]:
    return [{"source_line_id": 1, "quantity": 1, **pins}]


def _no_row(_row: dict, _seen: set) -> None:
    return


@pytest.mark.parametrize("key", _INV_BAD_KEYS)
def test_blue_invoice_rejects_invalid_line_pins(key: str) -> None:
    fake = FakeBridge()
    body = _auth(type="sale_invoice", id=9, lines=_inv_line(**{key: "文本A"}))
    denied = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []
    field = f"lines.0.{key}"
    with pytest.raises(ValueError, match=field.replace(".", r"\.") + " 不是有效的自定义项"):
        check_invoice_lines("sale_invoice", "dispatch", body["lines"])


@pytest.mark.parametrize("key", _INV_BAD_KEYS)
def test_blue_invoice_sources_reject_invalid_line_pins(key: str) -> None:
    fake = FakeBridge()
    sources = [
        {"id": 1, "lines": _inv_line(cbdefine4="文本A")},
        {"id": 2, "lines": _inv_line(**{key: "文本A"})},
    ]
    body = _auth(type="sale_invoice", sources=sources)
    denied = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []
    field = f"sources.1.lines.0.{key}"
    parsed = [CoGenSource.model_validate(one) for one in sources]
    with pytest.raises(ValueError, match=field.replace(".", r"\.") + " 不是有效的自定义项"):
        check_gen_sources("sale_invoice", "dispatch", (None, None), parsed, _no_row)


# 蓝字发票：表体价税合计 isum、表头扩展自定义项 chdefineN（SaleBillVouch_extradefine）。
_INV_HEAD = {"chdefine1": "文本A", "CHDEFINE12": 1.5, "cdefine1": "文本B", "cmemo": "DEMO-001"}


@pytest.mark.parametrize("value", [1.5, 2, 12.34, 1.1, 10**12, 0.01])
def test_blue_invoice_isum_passes_through(value: object) -> None:
    fake = FakeBridge()
    lines = _inv_line(isum=value, cbdefine1=1.5, cbdefine2=2)
    body = _auth(type="sale_invoice", id=9, head=_INV_HEAD, lines=lines)
    sent = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert sent.status_code == 200, sent.text
    _path, payload = fake.calls[0]
    assert payload["lines"] == lines
    assert payload["head"] == _INV_HEAD


def test_blue_invoice_sources_pass_isum_and_head_defines() -> None:
    fake = FakeBridge()
    second = [{"source_line_id": 2, "quantity": 1, "ISum": 2}]
    sources = [{"id": 1, "lines": _inv_line(isum=1.5)}, {"id": 2, "lines": second}]
    body = _auth(type="sale_invoice", head={"chdefine1": "文本A"}, sources=sources)
    sent = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert sent.status_code == 200, sent.text
    assert fake.calls[0][1]["sources"] == sources
    assert fake.calls[0][1]["head"] == {"chdefine1": "文本A"}


_BAD_SUMS = (
    ("1.5", "必须是大于 0"),
    (True, "必须是大于 0"),
    (0, "必须是大于 0"),
    (-1.5, "必须是大于 0"),
    (10**12 + 1, "必须是大于 0"),
    (1.005, "最多 2 位小数"),
    (12.345, "最多 2 位小数"),
    (1e-05, "最多 2 位小数"),
)


@pytest.mark.parametrize(("value", "message"), _BAD_SUMS)
def test_blue_invoice_rejects_bad_isum(value: object, message: str) -> None:
    fake = FakeBridge()
    body = _auth(type="sale_invoice", id=9, lines=_inv_line(isum=value))
    denied = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["field"] == "lines.0.isum"
    assert fake.calls == []
    with pytest.raises(ValueError, match=r"lines\.0\.isum " + message):
        check_invoice_lines("sale_invoice", "dispatch", body["lines"])


def test_blue_invoice_sources_reject_bad_isum() -> None:
    fake = FakeBridge()
    second = [{"source_line_id": 2, "quantity": 1, "isum": 2.001}]
    sources = [{"id": 1, "lines": _inv_line(isum=1.5)}, {"id": 2, "lines": second}]
    denied = _client(fake).post("/v1/co/vouchers/generate", json=_auth(type="sale_invoice", sources=sources))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["field"] == "sources.1.lines.0.isum"
    assert fake.calls == []


@pytest.mark.parametrize("source", ["sale_return", "sale_invoice"])
def test_red_invoice_rejects_isum(source: str) -> None:
    fake = FakeBridge()
    client = _client(fake)
    base = {"type": "sale_invoice", "id": 9, "source_type": source}
    # 红字校验抛普通 ValueError，响应只有笼统的「请求参数无效」；具体说明按校验函数核对。
    denied = client.post("/v1/co/vouchers/generate", json=_auth(**base, lines=_inv_line(isum=1.5)))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []
    with pytest.raises(ValueError, match="不能设置字段 isum"):
        check_red_sale_invoice(None, _inv_line(isum=1.5), allow_extra=source == "sale_return")


def test_red_flush_invoice_rejects_head_define() -> None:
    fake = FakeBridge()
    client = _client(fake)
    base = {"type": "sale_invoice", "id": 9, "source_type": "sale_invoice"}
    denied = client.post("/v1/co/vouchers/generate", json=_auth(**base, head={"chdefine1": "文本A"}))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []
    with pytest.raises(ValueError, match="不能设置字段 chdefine1"):
        check_red_sale_invoice({"chdefine1": "文本A"}, None)


_BAD_HEADS = (
    ({"chdefine0": "文本A"}, "head.chdefine0", "不是有效的自定义项"),
    ({"chdefine07": "文本A"}, "head.chdefine07", "不是有效的自定义项"),
    ({"chdefine100": 1.5}, "head.chdefine100", "不是有效的自定义项"),
    ({"chdefine2": True}, "head.chdefine2", "必须是字符串或数值"),
    ({"chdefine3": "长" * 121}, "head.chdefine3", "最多 120"),
)


@pytest.mark.parametrize(("head", "field", "message"), _BAD_HEADS)
def test_blue_invoice_rejects_bad_head_defines(head: dict, field: str, message: str) -> None:
    fake = FakeBridge()
    body = _auth(type="sale_invoice", id=9, head=head, lines=_inv_line())
    denied = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["field"] == field
    assert fake.calls == []
    with pytest.raises(ValueError, match=message):
        check_invoice_head_pins(head)
    sources = [CoGenSource.model_validate({"id": 1, "lines": _inv_line()})]
    with pytest.raises(ValueError, match=field.replace(".", r"\.")):
        check_gen_sources("sale_invoice", "dispatch", (None, None, head), sources, _no_row)


def test_blue_invoice_rejects_duplicate_isum_keys() -> None:
    fake = FakeBridge()
    body = _auth(type="sale_invoice", id=9, lines=_inv_line(isum=100, ISum=200))
    denied = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["field"] == "lines.0.isum"
    assert fake.calls == []
    with pytest.raises(ValueError, match=r"lines\.0\.isum 字段重复"):
        check_invoice_line_pins({"isum": 100, "ISum": 200}, "lines.0")


def test_invoice_head_pins_accept_valid_and_null() -> None:
    check_invoice_head_pins(None)
    check_invoice_head_pins(_INV_HEAD)
    check_invoice_head_pins({"chdefine99": None, "chdefine5": ""})
    check_invoice_line_pins({"isum": None}, "lines.0")
    # 红字、红冲由 co_gen_red_sale 拒绝，这里不查。
    check_invoice_lines("sale_invoice", "sale_return", _inv_line(isum="x"), {"chdefine0": 1})


# 蓝字发票：表头汇率 iexchrate；本位币只能是 1 由桥按来源币种判断。
@pytest.mark.parametrize("value", [7.1357, "7.1357", 7, 1])
def test_blue_invoice_rate_passes_through(value: object) -> None:
    fake = FakeBridge()
    client = _client(fake)
    head = {"iExchRate": value, "ddate": "2026-02-10"}
    lines = _inv_line(isum=1.5)
    sources = [{"id": 1, "lines": _inv_line()}, {"id": 2, "lines": [{"source_line_id": 2, "quantity": 1}]}]
    for body in (_auth(type="sale_invoice", id=9, head=head, lines=lines), _auth(type="sale_invoice", head=head, sources=sources)):
        sent = client.post("/v1/co/vouchers/generate", json=body)
        assert sent.status_code == 200, sent.text
    assert [payload["head"].get("iExchRate") for _path, payload in fake.calls] == [value, value]


@pytest.mark.parametrize("head", [
    {"iexchrate": 0}, {"iexchrate": -7.1}, {"iexchrate": "x"}, {"iexchrate": ""}, {"iexchrate": True},
    {"iexchrate": 7.1, "iExchRate": 7.1},
])
def test_blue_invoice_rejects_bad_rate(head: dict) -> None:
    fake = FakeBridge()
    client = _client(fake)
    sources = [{"id": 1, "lines": _inv_line()}]
    for body in (_auth(type="sale_invoice", id=9, head=head, lines=_inv_line()), _auth(type="sale_invoice", head=head, sources=sources)):
        denied = client.post("/v1/co/vouchers/generate", json=body)
        assert denied.status_code == 400, denied.text
        assert denied.json()["error"]["field"] == "head.iexchrate"
    assert fake.calls == []


@pytest.mark.parametrize("source", ["sale_return", "sale_invoice"])
def test_red_invoice_rejects_rate(source: str) -> None:
    fake = FakeBridge()
    body = _auth(type="sale_invoice", id=9, source_type=source, head={"iexchrate": 7.1}, lines=_inv_line())
    denied = _client(fake).post("/v1/co/vouchers/generate", json=body)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []
    with pytest.raises(ValueError, match="不能设置字段 iexchrate"):
        check_red_sale_invoice({"iexchrate": 7.1}, None, allow_extra=source == "sale_return")
