"""销售发票按行摘要（line_digests）：arap/voucher、arap/voucher/redo 原样转给桥（值去首尾空格）、形状不对或用错类型在 API 层 400、
repair 不能同给、OpenAPI 里有字段说明。桥是本地假桥。"""

from __future__ import annotations

import json

import pytest
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec
from u8co_api.co_models_arap_voucher import LINE_DIGESTS_MAX, check_line_digests

_VOUCHER = "/v1/co/arap/voucher"
_REDO = "/v1/co/arap/voucher/redo"
_SALE = {"flag": "AR", "type": "sale_invoice", "id": 1000006}
_PZ = "AR0000000004751"


def _send(path: str, body: dict) -> dict:
    with _Up() as server:
        response = _wired(server.base_url).post(path, json=_auth(**body))
        assert response.status_code == 200, response.text
        _method, _seen, raw = server.httpd.hits[-1]
    return json.loads(raw)


def test_forwards_line_digests_trimmed() -> None:
    sent = _send(_VOUCHER, {**_SALE, "line_digests": {"1000101": " 销售示例客户甲存货A ", "1000102": "销售示例客户甲存货B"}})
    assert set(sent) == _sealed("flag", "type", "id", "line_digests", "caller", "caller_trust")
    assert sent["line_digests"] == {"1000101": "销售示例客户甲存货A", "1000102": "销售示例客户甲存货B"}


def test_merge_forwards_line_digests() -> None:
    refs = [{"type": "sale_invoice", "id": 1000006}, {"type": "sale_invoice", "id": 1000007}]
    sent = _send(_VOUCHER, {"flag": "AR", "ids": refs, "line_digests": {"1000101": "A"}})
    assert sent["line_digests"] == {"1000101": "A"}


def test_redo_forwards_line_digests() -> None:
    sent = _send(_REDO, {"flag": "AR", "type": "sale_invoice", "pz_id": _PZ, "line_digests": {"101": " A "}})
    assert set(sent) == _sealed("flag", "type", "pz_id", "line_digests", "caller", "caller_trust")
    assert sent["line_digests"] == {"101": "A"}


def test_absent_line_digests_are_not_sent() -> None:
    assert "line_digests" not in _send(_VOUCHER, _SALE)


_BAD_DIGESTS = (
    ["A"],
    "A",
    {"1000101": 5},
    {"1000101": None},
    {"1000101": ""},
    {"1000101": "   "},
    {"1000101": "a\u0001b"},
    {"1000101": "a\u0085b"},
    {"1000101": "摘" * 121},
    {"0": "A"},
    {"012": "A"},
    {"a1": "A"},
    {"2147483648": "A"},
    {str(i): "A" for i in range(1, LINE_DIGESTS_MAX + 2)},
)


@pytest.mark.parametrize("value", _BAD_DIGESTS)
def test_bad_line_digests_are_400_before_the_bridge(value: object) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_VOUCHER, json=_auth(**_SALE, line_digests=value))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


@pytest.mark.parametrize(
    ("path", "body", "field"),
    [
        (_VOUCHER, {**_SALE, "line_digests": {"0": "A"}}, "line_digests.0"),
        (_VOUCHER, {**_SALE, "line_digests": {"1": " "}}, "line_digests.1"),
        (
            _VOUCHER,
            {
                "flag": "AR",
                "ids": [{"type": "sale_invoice", "id": 5}, {"type": "ar_bill", "id": 6}],
                "line_digests": {"1": "A"},
            },
            "line_digests",
        ),
        (_REDO, {"flag": "AR", "type": "sale_invoice", "pz_id": _PZ, "line_digests": {"01": "A"}}, "line_digests.01"),
        (_REDO, {"flag": "AR", "type": "sale_invoice", "pz_id": _PZ, "repair": True, "line_digests": {"1": "A"}}, "repair"),
    ],
)
def test_400_names_the_field(path: str, body: dict, field: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(path, json=_auth(**body))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"].get("field") == field
    assert fake.calls == []


def test_model_messages_match_the_bridge() -> None:
    with pytest.raises(ValueError, match=f"line_digests 最多 {LINE_DIGESTS_MAX} 行"):
        check_line_digests({str(i): "A" for i in range(1, LINE_DIGESTS_MAX + 2)})
    with pytest.raises(ValueError, match="发票表体行的 AutoID"):
        check_line_digests({"0": "A"})
    with pytest.raises(ValueError, match="1 到 120 字、不含控制字符的摘要"):
        check_line_digests({"1": " "})
    assert check_line_digests(None) is None
    assert check_line_digests({}) == {}
    assert check_line_digests({"1": "摘" * 120}) == {"1": "摘" * 120}


def test_openapi_documents_line_digests() -> None:
    spec = _spec()
    for path in (_VOUCHER, _REDO):
        op = spec["paths"][path]["post"]
        ref = op["requestBody"]["content"]["application/json"]["schema"]["$ref"].rsplit("/", 1)[-1]
        props = spec["components"]["schemas"][ref]["properties"]
        assert "摘要" in props["line_digests"]["description"]
