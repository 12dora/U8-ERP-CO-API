"""无来源新增（发货单、退货单、先开票销售发票、到货单、采购退货单、材料出库单）与产成品入库参照生产订单。桥是本地假桥。"""

from __future__ import annotations

import pytest
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_core_routes import _auth

_CREATE = "/v1/co/vouchers/create"
_GEN = "/v1/co/vouchers/generate"
_SA_HEAD = {"cCusCode": "C001", "cSTCode": "01", "dDate": "2026-09-28"}
_SA_LINE = {"cWhCode": "01", "cInvCode": "A001", "iQuantity": 2, "iTaxUnitPrice": 11.3}
_BODIES = {
    "dispatch": (_SA_HEAD, _SA_LINE),
    "sale_return": (dict(_SA_HEAD, cMemo="退货"), _SA_LINE),
    "sale_invoice": (dict(_SA_HEAD, cVouchType="27", red=True), _SA_LINE),
    "arrival": (
        {"cVenCode": "V001", "cMemo": "m"},
        {"cInvCode": "A001", "iQuantity": 1, "iOriTaxCost": 5, "cUnitID": "0102", "iNum": 0.5, "cFree1": "文本A"},
    ),
    "purchase_return": ({"cVenCode": "V001", "cMemo": "m"}, {"cInvCode": "A001", "iQuantity": 1, "iOriTaxCost": 5}),
    "purchase_invoice": (
        {"cVenCode": "V001", "cPBVCode": "X1", "red": True, "cexch_name": "美元", "cExchRate": 7.1, "cDefine1": "文本A"},
        {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 5, "cbMemo": "m", "cDefine22": "文本B"},
    ),
    "material_out": (
        {"cWhCode": "01", "cRdCode": "103"},
        {"cInvCode": "A001", "iQuantity": 1, "cBatch": "B1", "cPosition": "01"},
    ),
}


class _MadeDispatch(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        body = super().call(path, payload)
        if path == "/v1/vouchers/create" and payload.get("type") == "sale_invoice":
            body = dict(body, dispatch_id=77)
        return body


@pytest.mark.parametrize("kind", sorted(_BODIES))
def test_srcless_create_forwards_head_and_lines(kind: str) -> None:
    fake = FakeBridge()
    head, line = _BODIES[kind]
    made = _client(fake).post(_CREATE, json=_auth(type=kind, head=head, lines=[line]))
    assert made.status_code == 200, made.text
    path, sent = fake.calls[-1]
    assert path == "/v1/vouchers/create"
    assert sent["type"] == kind
    assert sent["head"] == head
    assert sent["lines"] == [line]


def test_srcless_create_forwards_ship_fields() -> None:
    # 发运方式的列名是 cSCCode；送货地址文本 cShipAddress 在发货单表上。旧名 cSCode 在登录前就 400（上面的拒绝用例）。
    fake = FakeBridge()
    head = dict(_SA_HEAD, cSCCode="01", cShipAddress="示例地址")
    made = _client(fake).post(_CREATE, json=_auth(type="dispatch", head=head, lines=[_SA_LINE]))
    assert made.status_code == 200, made.text
    path, sent = fake.calls[-1]
    assert path == "/v1/vouchers/create"
    assert sent["head"] == head


def test_invoice_create_returns_generated_dispatch() -> None:
    head, line = _BODIES["sale_invoice"]
    made = _client(_MadeDispatch()).post(_CREATE, json=_auth(type="sale_invoice", head=head, lines=[line]))
    assert made.status_code == 200, made.text
    assert made.json()["dispatch_id"] == 77


@pytest.mark.parametrize(
    ("kind", "head", "line"),
    (
        ("dispatch", {"cCusCode": "C001"}, _SA_LINE),
        ("dispatch", _SA_HEAD, {"cInvCode": "A001", "iQuantity": 1}),
        ("dispatch", dict(_SA_HEAD, iSOsID=1), _SA_LINE),
        ("dispatch", _SA_HEAD, dict(_SA_LINE, iQuantity=0)),
        ("dispatch", dict(_SA_HEAD, cSCode="01"), _SA_LINE),
        ("sale_return", _SA_HEAD, dict(_SA_LINE, iSOsID=3)),
        ("sale_return", _SA_HEAD, dict(_SA_LINE, iCorID=3)),
        ("sale_return", dict(_SA_HEAD, bReturnFlag=1), _SA_LINE),
        ("sale_return", _SA_HEAD, dict(_SA_LINE, iQuantity=-2)),
        ("sale_invoice", dict(_SA_HEAD, cVouchType="28"), _SA_LINE),
        ("sale_invoice", dict(_SA_HEAD, red="1"), _SA_LINE),
        ("dispatch", dict(_SA_HEAD, red=True), _SA_LINE),
        ("sale_invoice", _SA_HEAD, dict(_SA_LINE, iDLsID=5)),
        ("arrival", {"cMemo": "m"}, {"cInvCode": "A001", "iQuantity": 1}),
        ("arrival", {"cVenCode": "V001"}, {"cInvCode": "A001", "iQuantity": 1, "iPOsID": 3}),
        ("arrival", {"cVenCode": "V001"}, {"cInvCode": "A001", "iQuantity": 1, "iNum": 0}),
        ("purchase_return", {"cVenCode": "V001"}, {"cInvCode": "A001", "iQuantity": 1, "cFree11": "x"}),
        ("purchase_return", {"cMemo": "m"}, {"cInvCode": "A001", "iQuantity": 1}),
        ("purchase_invoice", {"cVenCode": "V001"}, {"cInvCode": "A001", "iPBVQuantity": 1}),
        ("purchase_invoice", {"cPBVCode": "X1"}, {"cInvCode": "A001", "iPBVQuantity": 1}),
        ("purchase_invoice", {"cVenCode": "V001", "cPBVCode": "X1"}, {"cInvCode": "A001", "iQuantity": 1}),
        ("purchase_invoice", {"cVenCode": "V001", "cPBVCode": "X1"}, {"cInvCode": "A001", "iPBVQuantity": -1}),
        ("purchase_invoice", {"cVenCode": "V001", "cPBVCode": "X1", "red": "1"}, {"cInvCode": "A001", "iPBVQuantity": 1}),
        ("purchase_invoice", {"cVenCode": "V001", "cPBVCode": "X1", "cPBVBillType": 1}, {"cInvCode": "A001", "iPBVQuantity": 1}),
        ("purchase_invoice", {"cVenCode": "V001", "cPBVCode": "X1"}, {"cInvCode": "A001", "iPBVQuantity": 1, "iPOsID": 3}),
        ("purchase_return", {"cVenCode": "V001"}, {"cInvCode": "A001", "iQuantity": -1}),
        ("purchase_return", {"cVenCode": "V001"}, {"cInvCode": "A001", "iQuantity": 1, "iCorID": 3}),
        ("material_out", {"cRdCode": "103"}, {"cInvCode": "A001", "iQuantity": 1}),
        ("material_out", {"cWhCode": "01", "dDate": "2026/09/28"}, {"cInvCode": "A001", "iQuantity": 1}),
        ("material_out", {"cWhCode": "01"}, {"cInvCode": "A001", "iQuantity": 1, "iMPoIds": 9}),
        ("material_out", {"cWhCode": "01"}, {"cInvCode": "A001", "iQuantity": True}),
    ),
)
def test_srcless_create_rejects_bad_body_before_bridge(kind: str, head: dict, line: dict) -> None:
    fake = FakeBridge()
    refused = _client(fake).post(_CREATE, json=_auth(type=kind, head=head, lines=[line]))
    assert refused.status_code == 400, refused.text
    assert fake.calls == []


_FEE_HEAD = {"cVenCode": "V001", "cPBVCode": "X1", "cPBVBillType": "03"}
_FEE_LINE = {"cInvCode": "A001", "iOriSum": "1000.33"}


@pytest.mark.parametrize(
    ("head", "line"),
    (
        (_FEE_HEAD, _FEE_LINE),
        (dict(_FEE_HEAD, iDiscountTaxType=0, red=True), dict(_FEE_LINE, iPBVQuantity=2, iTaxRate=9)),
        (_FEE_HEAD, {"cInvCode": "A001", "iPBVQuantity": 1, "iOriTaxCost": 5}),
        (dict(_FEE_HEAD, iPBVTaxRate=99.9), _FEE_LINE),
        (dict(_FEE_HEAD, cPBVBillType="01", iPBVTaxRate=110), {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 5}),
    ),
)
def test_freight_invoice_create_forwards(head: dict, line: dict) -> None:
    fake = FakeBridge()
    made = _client(fake).post(_CREATE, json=_auth(type="purchase_invoice", head=head, lines=[line]))
    assert made.status_code == 200, made.text
    sent = fake.calls[-1][1]
    assert (sent["head"], sent["lines"]) == (head, [line])


@pytest.mark.parametrize(
    ("head", "line"),
    (
        (dict(_FEE_HEAD, cPBVBillType="01"), dict(_FEE_LINE, iPBVQuantity=1)),
        (dict(_FEE_HEAD, cPBVBillType="01", iDiscountTaxType=1), {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 5}),
        (dict(_FEE_HEAD, cPBVBillType="01"), {"cInvCode": "A001", "iOriCost": 5}),
        (dict(_FEE_HEAD, iDiscountTaxType=2), _FEE_LINE),
        (_FEE_HEAD, dict(_FEE_LINE, iOriSum="1.001")),
        (_FEE_HEAD, dict(_FEE_LINE, iOriSum=0)),
        (_FEE_HEAD, dict(_FEE_LINE, iOriCost=1)),
        (_FEE_HEAD, dict(_FEE_LINE, iTaxRate=100)),
        (_FEE_HEAD, dict(_FEE_LINE, iTaxRate="99.99999")),
        (dict(_FEE_HEAD, iPBVTaxRate="99.99995"), _FEE_LINE),
        (dict(_FEE_HEAD, iPBVTaxRate=110), {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 100}),
        (dict(_FEE_HEAD, iPBVTaxRate=100), _FEE_LINE),
        (_FEE_HEAD, {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 5, "iOriSum": ""}),
        (_FEE_HEAD, {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 5, "iOriSum": None}),
        (dict(_FEE_HEAD, cPBVBillType="01"), {"cInvCode": "A001", "iPBVQuantity": 1, "iOriCost": 5, "iOriSum": None}),
        (_FEE_HEAD, {"cInvCode": "A001", "iOriTaxCost": 5}),
    ),
)
def test_freight_invoice_create_refuses(head: dict, line: dict) -> None:
    fake = FakeBridge()
    refused = _client(fake).post(_CREATE, json=_auth(type="purchase_invoice", head=head, lines=[line]))
    assert refused.status_code == 400, refused.text
    assert fake.calls == []


def test_product_in_from_production_order_forwards_source_type() -> None:
    fake = FakeBridge()
    lines = [{"source_line_id": 1000000051, "quantity": 2}]
    body = _auth(type="product_in", id=1000000052, source_type="production_order", head={"cWhCode": "10"}, lines=lines)
    made = _client(fake).post(_GEN, json=body)
    assert made.status_code == 200, made.text
    assert made.json()["source_type"] == "production_order"
    path, sent = fake.calls[-1]
    assert path == "/v1/vouchers/generate"
    assert sent["source_type"] == "production_order"
    assert sent["lines"] == lines


def test_product_in_generate_forwards_position() -> None:
    fake = FakeBridge()
    lines = [{"source_line_id": 1000000051, "quantity": 1, "cposition": "01"}]
    body = _auth(type="product_in", id=1000000052, source_type="production_order", head={"cWhCode": "01"}, lines=lines)
    made = _client(fake).post(_GEN, json=body)
    assert made.status_code == 200, made.text
    assert fake.calls[-1][1]["lines"] == lines


def test_product_in_from_production_order_forwards_lines() -> None:
    fake = FakeBridge()
    lines = [{"source_line_id": 1, "quantity": 1}, {"source_line_id": 2, "quantity": 1}]
    body = _auth(type="product_in", id=1, source_type="production_order", head={"cWhCode": "10"}, lines=lines)
    made = _client(fake).post(_GEN, json=body)
    assert made.status_code == 200, made.text
    assert len(fake.calls) == 1


def test_srcless_create_rejects_more_than_six_decimals() -> None:
    fake = FakeBridge()
    head, line = _BODIES["material_out"]
    refused = _client(fake).post(_CREATE, json=_auth(type="material_out", head=head, lines=[dict(line, iQuantity=0.1234567)]))
    assert refused.status_code == 400, refused.text
    assert fake.calls == []


def test_material_out_create_accepts_project_on_lines_only() -> None:
    fake = FakeBridge()
    head, line = _BODIES["material_out"]
    project = {"cItem_class": "00", "cItemCode": "DEMO-001"}
    made = _client(fake).post(_CREATE, json=_auth(type="material_out", head=head, lines=[dict(line, **project)]))
    assert made.status_code == 200, made.text
    assert fake.calls[-1][1]["lines"] == [dict(line, **project)]
    refused = _client(fake).post(_CREATE, json=_auth(type="material_out", head=dict(head, **project), lines=[line]))
    assert refused.status_code == 400, refused.text


@pytest.mark.parametrize("kind", ["other_in", "other_out"])
def test_other_stock_create_forwards_red_quantity_and_project(kind: str) -> None:
    fake = FakeBridge()
    lines = [{"cinvcode": "I0001", "iquantity": -2, "iprice": -10, "citem_class": "00", "citemcode": "DEMO-001"}]
    made = _client(fake).post(_CREATE, json=_auth(type=kind, head={"cwhcode": "W01"}, lines=lines))
    assert made.status_code == 200, made.text
    assert fake.calls[-1][1]["lines"] == lines


def test_material_out_create_accepts_lot_dates_on_lines() -> None:
    fake = FakeBridge()
    head, line = _BODIES["material_out"]
    dated = dict(line, cBatch="B1", dMadeDate="2026-01-01", dVDate="2026-02-01")
    made = _client(fake).post(_CREATE, json=_auth(type="material_out", head=head, lines=[dated]))
    assert made.status_code == 200, made.text
    assert fake.calls[-1][1]["lines"] == [dated]
