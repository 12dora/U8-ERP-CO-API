"""发运方式、付款条件和三张对照表档案的转发与编码长度；账套清单 meta/accounts；meta/fields 的自定义项设置。"""

from __future__ import annotations

import json

import pytest
from tests.support import base_claims, entry, write_keys
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_update_close_gen import _enum, _spec
from u8co_api.co_models_arc import ArcGetIn, ArcListIn

_ARC = "/v1/co/archives/"
_CODES = {
    "shipping_choice": "01",
    "pay_condition": "001",
    "voucher_rd_style": "0301",
    "warehouse_inventory": "01:I0001",
    "inventory_position": "I0001:0101",
}
# 仓库存货对照只读；U8 不提供修改的两张对照表只新增、删除。
_NO_DELETE = {"warehouse_inventory"}
_NO_UPDATE = {"warehouse_inventory", "voucher_rd_style", "inventory_position"}
_FORWARD = tuple(
    (_ARC + "delete", _auth(archive=name, code=code), _sealed("archive", "code"))
    for name, code in _CODES.items()
    if name not in _NO_DELETE
) + (
    (
        _ARC + "create",
        _auth(archive="inventory_position", code="I0001:0101", fields={"iprior": 1}),
        _sealed("archive", "code", "fields"),
    ),
    (
        _ARC + "update",
        _auth(archive="pay_condition", code="001", fields={"creditdays": 45}),
        _sealed("archive", "code", "fields"),
    ),
)


@pytest.mark.parametrize(("path", "body", "keys"), _FORWARD)
def test_contrast_archives_forward(path: str, body: dict, keys: set[str]) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(path, json=body)
        assert response.status_code == 200, response.text
        _method, seen, raw = server.httpd.hits[-1]
    assert seen == "/u8co/v1" + path.removeprefix("/v1/co")
    sent = json.loads(raw)
    assert set(sent) == write_keys(path, keys)
    assert (sent["archive"], sent["code"]) == (body["archive"], body["code"])


@pytest.mark.parametrize(
    ("archive", "code"),
    (
        ("shipping_choice", "001"),
        ("pay_condition", "0001"),
        ("voucher_rd_style", "03010"),
        ("warehouse_inventory", "I0001"),
        ("warehouse_inventory", "0" * 11 + ":I0001"),
        ("inventory_position", "I0001:" + "0" * 21),
        ("inventory_position", "I:0001:0101"),
        ("inventory_position", "I\\0001:0101"),
        ("warehouse_inventory", "01:A:1"),
    ),
)
def test_contrast_archives_reject_codes(archive: str, code: str) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_ARC + "get", json=_auth(archive=archive, code=code))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


@pytest.mark.parametrize(
    ("archive", "code"),
    (
        ("inventory_position", "I\\:0001\\\\:0101"),
        ("inventory_position", "\\:" * 60 + ":" + "\\\\" * 20),
        ("warehouse_inventory", "01:A\\:1"),
    ),
)
def test_contrast_archives_escaped_codes(archive: str, code: str) -> None:
    auth = {"acc": "801", "operator": "op001", "password": "x"}
    assert ArcGetIn(**auth, archive=archive, code=code).code == code
    assert ArcListIn(**auth, archive=archive, after=code).after == code


def test_openapi_lists_contrast_archives() -> None:
    spec = _spec()
    missing = {"ArcCreateIn": _NO_DELETE, "ArcUpdateIn": _NO_UPDATE, "ArcKeyIn": _NO_DELETE}
    for schema in ("ArcCreateIn", "ArcUpdateIn", "ArcKeyIn", "ArcGetIn", "ArcListIn"):
        listed = set(_enum(spec, schema, "archive"))
        assert set(_CODES) - listed == missing.get(schema, set()), schema


class AccountsBridge(FakeBridge):
    def __init__(self) -> None:
        super().__init__()
        self.asked: list[list[str]] = []

    def account_sets(self, accounts: list[str]) -> dict:
        self.asked.append(accounts)
        rows = [{"acc": acc, "name": "示例账套", "read_only": False, "years": []} for acc in [*accounts, "999"]]
        return {"ok": True, "accounts": rows}


def test_account_sets_are_limited_to_the_caller() -> None:
    fake = AccountsBridge()
    client = _client(
        fake,
        claims=base_claims(u8co_accounts=["802", "803"], u8co_read=True),
        trust=(entry(accounts_claim="u8co_accounts"),),
        co_accounts=("801", "802", "803"),
        read_only_accounts=("803",),
    )
    response = client.get("/v1/co/meta/accounts")
    assert response.status_code == 200, response.text
    assert fake.asked == [["802", "803"]]
    assert [(row["acc"], row["read_only"]) for row in response.json()["accounts"]] == [("802", False), ("803", True)]


def test_account_sets_need_a_token() -> None:
    assert _client(AccountsBridge(), auth=False).get("/v1/co/meta/accounts").status_code == 401


def test_fields_forwards_user_defines_with_class() -> None:
    body = _auth(user_defines=True, values=True)
    body["class"] = "单据头"
    with _Up() as server:
        response = _wired(server.base_url).post("/v1/co/meta/fields", json=body)
        assert response.status_code == 200, response.text
        sent = json.loads(server.httpd.hits[-1][2])
    assert (sent["user_defines"], sent["class"], sent["values"]) == (True, "单据头", True)
    assert "define_class" not in sent


@pytest.mark.parametrize(
    "extra",
    ({"user_defines": True, "gl": True}, {"gl": True, "class": "单据头"}, {"gl": True, "values": True}),
)
def test_fields_user_define_keys_need_the_target(extra: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post("/v1/co/meta/fields", json=_auth(**extra))
    assert denied.status_code == 400, denied.text
    assert fake.calls == []
