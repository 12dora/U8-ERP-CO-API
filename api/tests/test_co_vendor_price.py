"""供应商存货调价单（vendor_price_adjust）：名单、字段校验与 overwrite，规则与桥 PuPriceReq 一致。"""

from __future__ import annotations

from typing import get_args

import pytest
from pydantic import ValidationError

from tests.test_co_core_routes import _auth
from u8co_api.co_models import (
    CoCreateIn,
    CoVoucherVerifyIn,
    CoVoucherVerifyOut,
    CreateType,
    DeleteType,
    VerifyType,
    VoucherType,
)
from u8co_api.co_models_edit import CoUpdateIn, UpdateType
from u8co_api.co_models_reports_stock import ReportPriceListIn

_KIND = "vendor_price_adjust"
_HEAD = {"ddate": "2026-01-05", "iSupplyType": 4, "bTaxCost": True, "cDefine1": "x"}
_LINE = {"cVenCode": "S900001", "cInvCode": "I900001", "iTaxUnitPrice": 11.3, "fMinQuantity": 100, "cFree1": "a"}


def _create(head: dict, line: dict, **more: object) -> CoCreateIn:
    return CoCreateIn.model_validate(_auth(type=_KIND, head=head, lines=[line], **more))


def test_type_lists() -> None:
    for names in (VoucherType, VerifyType, CreateType, DeleteType, UpdateType):
        assert _KIND in get_args(names)


@pytest.mark.parametrize(
    "line",
    [
        _LINE,
        {"operationtype": 1, "ipriceid": 7, "iunitprice": 9},
        {"operationtype": "2", "ipriceid": 7, "cbodymemo": "m", "cdefine22": "x"},
    ],
)
def test_create_accepts(line: dict) -> None:
    assert _create(_HEAD, line, overwrite=True).overwrite is True


@pytest.mark.parametrize(
    ("head", "line"),
    [
        ({"isupplytype": 5}, _LINE),
        ({"cverifier": "x"}, _LINE),
        ({"ddate": "2026/01/05"}, _LINE),
        ({}, {"cvencode": "S900001", "cinvcode": "I900001"}),
        ({}, {"cinvcode": "I900001", "iunitprice": 1}),
        ({}, dict(_LINE, iunitprice=1)),
        ({}, dict(_LINE, ipriceid=3)),
        ({}, dict(_LINE, fMinQuantity=-1)),
        ({}, dict(_LINE, cwhcode="W01")),
        ({}, dict(_LINE, itaxrate="nan")),
        ({}, {"operationtype": 1, "iunitprice": 1}),
        ({}, {"operationtype": 2, "ipriceid": 3, "iunitprice": 1}),
        ({}, {"operationtype": 3, "ipriceid": 3}),
    ],
)
def test_create_refuses(head: dict, line: dict) -> None:
    with pytest.raises(ValidationError):
        _create(head, line)


def test_update_rows() -> None:
    lines = [
        {"op": "update", "line_id": 5, "denddate": ""},
        {"op": "delete", "line_id": 6},
        {"op": "add", "operationtype": 2, "ipriceid": 7},
    ]
    assert CoUpdateIn.model_validate(_auth(type=_KIND, id=1, lines=lines)).overwrite is None
    with pytest.raises(ValidationError, match="请删除该行后新增"):
        CoUpdateIn.model_validate(_auth(type=_KIND, id=1, lines=[{"op": "update", "line_id": 5, "ipriceid": 7}]))


def test_overwrite_only_for_this_type() -> None:
    assert CoVoucherVerifyIn.model_validate(_auth(type=_KIND, id=1, action="verify", overwrite=True)).overwrite
    with pytest.raises(ValidationError, match="overwrite"):
        CoVoucherVerifyIn.model_validate(_auth(type="purchase_order", id=1, action="verify", overwrite=False))


def test_price_list_currency() -> None:
    assert ReportPriceListIn.model_validate(_auth(kind="vendor", currency="美元")).currency == "美元"


@pytest.mark.parametrize("key", ["ipriceid", "operationtype", "iunitprice"])
def test_boolean_is_not_a_number(key: str) -> None:
    line = {"operationtype": 1, "ipriceid": 7, key: True}
    with pytest.raises(ValidationError, match="必须是数字"):
        _create({}, line)
    assert _create({"btaxcost": True}, dict(_LINE, bsales=False, bendpricelist=True)).lines


@pytest.mark.parametrize(
    "effects",
    [
        {"prices": [{"line_id": 3, "price_id": 21, "effect": "added"}], "ended_price_ids": [8]},
        {"prices_kept": True},
    ],
)
def test_verify_response_keeps_price_effects(effects: dict) -> None:
    body = {"ok": True, "type": _KIND, "id": 1, "action": "verify" if "prices" in effects else "unverify", **effects}
    out = CoVoucherVerifyOut.model_validate(body).model_dump(exclude_unset=True)
    assert {key: out[key] for key in effects} == effects
