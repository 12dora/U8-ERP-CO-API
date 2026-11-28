"""archives/list extras: keys_only forwarding, end_date / disabled, bank-account and account leaf response fields."""

from __future__ import annotations

import json

import pytest
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_update_close_gen import _spec

_LIST = "/v1/co/archives/list"


@pytest.mark.parametrize("archive", ["customer", "person", "voucher_sign", "exchange_rate"])
def test_keys_only_forwards_to_bridge(archive: str) -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        response = client.post(_LIST, json=_auth(archive=archive, keys_only=True, limit=500))
        assert response.status_code == 200, response.text
        _method, seen, raw = server.httpd.hits[-1]
    assert seen == "/u8co/v1/archives/list"
    sent = json.loads(raw)
    assert set(sent) == _sealed("archive", "keys_only", "limit")
    assert sent["keys_only"] is True


@pytest.mark.parametrize("value", ["true", 1, 0, "yes"])
def test_keys_only_must_be_boolean(value: object) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_LIST, json=_auth(archive="customer", keys_only=value))
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


class _EndBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if payload.get("keys_only"):
            items = [{"code": "C001", "ufts": "25328063"}]
        else:
            ended = {"code": "C001", "name": "张三商行", "class_code": "01", "ufts": "25328063"}
            ended.update(end_date="2024-12-31", disabled=True)
            active = {"code": "C002", "name": "李四", "class_code": "01", "ufts": "25328070"}
            active.update(end_date=None, disabled=False)
            items = [ended, active]
        return {"ok": True, "archive": "customer", "items": items, "next": None, "watermark": "25328099"}


def test_list_keeps_end_date_and_disabled() -> None:
    client = _client(_EndBridge())
    listed = client.post(_LIST, json=_auth(archive="customer"))
    assert listed.status_code == 200, listed.text
    ended, active = listed.json()["items"]
    assert (ended["end_date"], ended["disabled"]) == ("2024-12-31", True)
    assert active["disabled"] is False
    assert "end_date" not in active


def test_keys_only_response_has_code_and_ufts_only() -> None:
    client = _client(_EndBridge())
    listed = client.post(_LIST, json=_auth(archive="customer", keys_only=True))
    assert listed.status_code == 200, listed.text
    assert listed.json()["items"] == [{"code": "C001", "ufts": "25328063"}]


class _ColsBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, payload))
        if payload["archive"] == "account":
            items = [{"code": "1001", "name": "科目A", "leaf": True}, {"code": "10", "name": "科目B", "leaf": False}]
        else:
            bank = {"code": "P900001:6222000001", "name": "开户行A", "class_code": "P900001", "bank_code": "001"}
            bank.update(account_name="文本A", default=True)
            empty = {"code": "P900001:6222000002", "name": "开户行B", "class_code": "P900001", "bank_code": ""}
            empty.update(account_name="", default=False)
            null = {"code": "P900001:6222000003", "name": "开户行C", "class_code": "P900001", "bank_code": None}
            null.update(account_name=None, default=False)
            items = [bank, empty, null]
        return {"ok": True, "archive": payload["archive"], "items": items, "next": None, "watermark": None}


@pytest.mark.parametrize("archive", ["customer_bank", "vendor_bank"])
def test_list_passes_bank_account_fields(archive: str) -> None:
    client = _client(_ColsBridge())
    banks = client.post(_LIST, json=_auth(archive=archive)).json()["items"]
    assert (banks[0]["account_name"], banks[0]["bank_code"], banks[0]["default"]) == ("文本A", "001", True)
    # 空字符串原样返回，NULL 省略，false 保留。
    assert (banks[1]["account_name"], banks[1]["bank_code"], banks[1]["default"]) == ("", "", False)
    assert "account_name" not in banks[2] and "bank_code" not in banks[2]
    assert banks[2]["default"] is False


def test_list_passes_account_leaf() -> None:
    accounts = _client(_ColsBridge()).post(_LIST, json=_auth(archive="account")).json()["items"]
    assert [item["leaf"] for item in accounts] == [True, False]


def test_openapi_documents_extras() -> None:
    schemas = _spec()["components"]["schemas"]
    assert schemas["ArcListIn"]["properties"]["keys_only"]
    item = schemas["ArcListItem"]["properties"]
    assert "end_date" in item
    assert "customer" in item["disabled"]["description"]
    assert {"account_name", "bank_code", "default", "leaf"} <= set(item)
    assert "account" in item["leaf"]["description"]
