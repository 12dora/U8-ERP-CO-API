"""销售发票制单改写收入科目（income_accounts）和预演模拟审核（with_arap_verify）：arap/voucher 原样转给桥（值去首尾空格）、
形状不对或用错类型在 API 层 400、OpenAPI 里有字段说明。桥是本地假桥。"""

from __future__ import annotations

import json

import pytest
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_models_arap_voucher import INCOME_ACCOUNTS_MAX, CoArapVoucherIn, CoArapVoucherOut, check_income_accounts

_VOUCHER = "/v1/co/arap/voucher"
_SALE = {"flag": "AR", "type": "sale_invoice", "id": 1000006}


def _send(body: dict) -> dict:
    with _Up() as server:
        response = _wired(server.base_url).post(_VOUCHER, json=_auth(**body))
        assert response.status_code == 200, response.text
        _method, _seen, raw = server.httpd.hits[-1]
    return json.loads(raw)


def test_forwards_income_accounts_trimmed() -> None:
    sent = _send({**_SALE, "income_accounts": {"1000101": " 600104 ", "1000102": "600102"}})
    assert set(sent) == _sealed("flag", "type", "id", "income_accounts", "caller", "caller_trust")
    assert sent["income_accounts"] == {"1000101": "600104", "1000102": "600102"}


def _mix(*kinds: str) -> list[dict]:
    return [{"type": kind, "id": at + 5} for at, kind in enumerate(kinds)]


def test_invoice_with_bill_forwards_income_accounts() -> None:
    for refs in (_mix("sale_invoice", "ar_bill"), _mix("ar_bill", "sale_invoice")):
        sent = _send({"flag": "AR", "type": "sale_invoice", "ids": refs, "income_accounts": {"1000101": "600104"}})
        assert (sent["ids"], sent["income_accounts"]) == (refs, {"1000101": "600104"})


def test_forwards_opposite_accounts_trimmed() -> None:
    """对方分录换方向的科目：单张、任意混合合并都原样转给桥。"""
    note = {"flag": "AR", "type": "ar_bill", "id": 5}
    mixed = {"flag": "AR", "type": "sale_invoice", "ids": _mix("sale_invoice", "ar_bill", "ar_bill")}
    for body in (note, mixed, {"flag": "AP", "type": "ap_bill", "id": 5}):
        assert _send({**body, "opposite_accounts": [" 660104 ", "640101"]})["opposite_accounts"] == ["660104", "640101"]


@pytest.mark.parametrize(
    ("flag", "refs"),
    (
        ("AR", _mix("sale_invoice", "sale_invoice", "ar_bill")),
        ("AR", _mix("sale_invoice", "ar_bill", "ar_bill")),
        ("AR", _mix("sale_invoice", "ar_receipt")),
        ("AR", _mix("ar_bill", "ar_receipt")),
        ("AP", _mix("purchase_invoice", "ap_bill")),
    ),
)
def test_other_mixtures_refuse_income_accounts(flag: str, refs: list[dict]) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_VOUCHER, json=_auth(flag=flag, ids=refs, income_accounts={"1": "6001"}))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["field"] == "income_accounts"
    assert fake.calls == []


def test_merge_forwards_income_accounts() -> None:
    refs = [{"type": "sale_invoice", "id": 1000006}, {"type": "sale_invoice", "id": 1000007}]
    sent = _send({"flag": "AR", "ids": refs, "income_accounts": {"1000101": "600104"}})
    assert sent["income_accounts"] == {"1000101": "600104"}
    assert sent["type"] == "sale_invoice"


def test_absent_fields_are_not_sent() -> None:
    sent = _send(_SALE)
    assert "income_accounts" not in sent
    assert "with_arap_verify" not in sent


def test_with_arap_verify_is_kept_for_the_bridge() -> None:
    # 预演经假桥要真桥的预演响应，这里只看模型交给桥的正文。
    body = {**_auth(**_SALE), "with_arap_verify": True, "dry_run": True, "income_accounts": {"1000101": "600104"}}
    sent = CoArapVoucherIn.model_validate(body).model_dump(exclude_none=True)
    assert sent["with_arap_verify"] is True
    assert sent["dry_run"] is True
    assert sent["income_accounts"] == {"1000101": "600104"}


_BAD_ACCOUNTS = (
    ["600104"],
    "600104",
    {"1000101": 600104},
    {"1000101": ""},
    {"1000101": "60 0104"},
    {"1000101": "6" * 41},
    {"0": "600104"},
    {"012": "600104"},
    {"a1": "600104"},
    {" 1": "600104"},
    {"2147483648": "600104"},
    {str(i): "600104" for i in range(1, INCOME_ACCOUNTS_MAX + 2)},
)


@pytest.mark.parametrize("value", _BAD_ACCOUNTS)
def test_bad_income_accounts_are_400_before_the_bridge(value: object) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_VOUCHER, json=_auth(**_SALE, income_accounts=value))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


@pytest.mark.parametrize(
    "body",
    [
        {"flag": "AR", "type": "ar_receipt", "id": 5, "income_accounts": {"1": "600104"}},
        {"flag": "AP", "type": "ap_payment", "id": 5, "income_accounts": {"1": "6401"}},
        {**_SALE, "with_arap_verify": True},
        {**_SALE, "with_arap_verify": True, "dry_run": False},
        {"flag": "AR", "type": "ar_bill", "id": 5, "with_arap_verify": True, "dry_run": True},
        {**_SALE, "with_arap_verify": "yes", "dry_run": True},
    ],
)
def test_misused_fields_are_400_before_the_bridge(body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_VOUCHER, json=_auth(**body))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


@pytest.mark.parametrize(
    ("body", "field"),
    [
        ({**_SALE, "income_accounts": {"0": "6001"}}, "income_accounts.0"),
        ({**_SALE, "income_accounts": {"1": "60 01"}}, "income_accounts.1"),
        ({"flag": "AR", "type": "ar_receipt", "id": 5, "income_accounts": {"1": "6001"}}, "income_accounts"),
        ({**_SALE, "opposite_accounts": []}, "opposite_accounts"),
        ({**_SALE, "opposite_accounts": [str(i) for i in range(1, 102)]}, "opposite_accounts"),
        ({**_SALE, "opposite_accounts": ["6601", "66 01"]}, "opposite_accounts.1"),
        ({**_SALE, "opposite_accounts": ["6601", " 6601"]}, "opposite_accounts.1"),
        ({"flag": "AR", "type": "ar_receipt", "id": 5, "opposite_accounts": ["6601"]}, "opposite_accounts"),
        ({**_SALE, "opposite_accounts": ["6601"], "use_engine": True, "dry_run": True}, "use_engine"),
        ({**_SALE, "with_arap_verify": True}, "with_arap_verify"),
        ({"flag": "AR", "type": "ar_bill", "id": 5, "with_arap_verify": True, "dry_run": True}, "with_arap_verify"),
    ],
)
def test_400_names_the_field(body: dict, field: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_VOUCHER, json=_auth(**body))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"].get("field") == field


def test_model_messages_match_the_bridge() -> None:
    with pytest.raises(ValueError, match=f"income_accounts 最多 {INCOME_ACCOUNTS_MAX} 行"):
        check_income_accounts({str(i): "6001" for i in range(1, INCOME_ACCOUNTS_MAX + 2)})
    with pytest.raises(ValueError, match="发票表体行的 AutoID"):
        check_income_accounts({"0": "6001"})
    with pytest.raises(ValueError, match="不超过 40 位、不含空白的科目编码"):
        check_income_accounts({"1": " "})
    assert check_income_accounts(None) is None
    assert check_income_accounts({}) == {}


def test_response_keeps_income_lines() -> None:
    body = {
        "ok": True, "flag": "AR", "type": "sale_invoice", "id": 1000006, "pz_id": "AR0000000000001",
        "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1},
        "lines": [],
        "income_lines": [
            {"bill_code": "SOZP0000000001", "line_id": 1000101, "inventory": "INV001", "amount": 100.0,
             "default_account": "6001", "account": "600104", "overridden": True, "entry": 2},
        ],
    }
    out = CoArapVoucherOut.model_validate(body)
    assert out.income_lines is not None and out.income_lines[0].account == "600104"


def test_openapi_documents_new_fields() -> None:
    spec = _spec()
    op = spec["paths"][_VOUCHER]["post"]
    ref = op["requestBody"]["content"]["application/json"]["schema"]["$ref"].rsplit("/", 1)[-1]
    props = spec["components"]["schemas"][ref]["properties"]
    assert "对方科目" in props["income_accounts"]["description"]
    assert "dry_run" in props["with_arap_verify"]["description"]
