"""幂等键执行判定 /v1/co/idempotency/status：读权限、caller 按令牌（不取自请求体）、校验、转发、示例。"""

from __future__ import annotations

import pytest
from tests.support import base_claims
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.auth import Caller
from u8co_api.co_routes_idem_status import (
    _IN_EXAMPLE,
    _OUT_EXAMPLE,
    STATUS_HELP,
    STATUS_SUMMARY,
    IdemStatusIn,
    IdemStatusOut,
    status_fields,
)

_PATH = "/v1/co/idempotency/status"
_BRIDGE = "/v1/idempotency/status"
_KEY = "order-2026-0001"
_ROUTE = "/v1/co/vouchers/create"


class StatusBridge(FakeBridge):
    def __init__(self, reply: dict | None = None) -> None:
        super().__init__()
        self.reply = reply

    def call(self, path: str, payload: dict) -> dict:
        if path == _BRIDGE:
            self.calls.append((path, dict(payload)))
            return self.reply if self.reply is not None else {"ok": True, "state": "not_executed", "fenced": True}
        return super().call(path, payload)


def _body(route: str = _ROUTE, **extra) -> dict:
    return _auth(key=_KEY, route=route, **extra)


def test_access_is_read() -> None:
    assert ACCESS["co:idempotency/status"] == READ


def test_forwards_key_route_and_token_caller() -> None:
    fake = StatusBridge()
    ok = _client(fake).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    assert ok.json() == {"ok": True, "state": "not_executed", "fenced": True}
    path, payload = fake.calls[0]
    assert path == _BRIDGE
    assert payload["idempotency_key"] == _KEY
    assert payload["caller"] == "tool:tool-a"
    assert payload["route"] == "/u8co/v1/vouchers/create"
    assert "key" not in payload


def test_route_is_required() -> None:
    # 台账没有行时桥据原请求的路由找文件记录（台账上线前的键），不给 route 就不能判定，400、不转给桥。
    fake = StatusBridge()
    denied = _client(fake).post(_PATH, json=_auth(key=_KEY))
    assert denied.status_code == 400
    assert denied.json()["error"]["field"] == "route"
    assert fake.calls == []


def test_route_is_forwarded_as_the_bridge_route() -> None:
    fake = StatusBridge()
    ok = _client(fake).post(_PATH, json=_body(route="/v1/co/vouchers/create"))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["route"] == "/u8co/v1/vouchers/create"
    fake = StatusBridge()
    _client(fake).post(_PATH, json=_body(route="/v1/co/intercompany/generate_buyer"))
    assert fake.calls[0][1]["route"] == "/u8co/v1/vouchers/generate"


def test_caller_is_the_same_as_on_the_original_write() -> None:
    fake = StatusBridge()
    client = _client(fake)
    create = _auth(type="sale_order", head={"a": "b"}, lines=[{"a": 1}])
    assert client.post("/v1/co/vouchers/create", json=create, headers={"Idempotency-Key": _KEY}).status_code == 200
    assert client.post(_PATH, json=_body()).status_code == 200
    original, status = fake.calls[0][1], fake.calls[1][1]
    assert original["caller"] == status["caller"]
    assert original["idempotency_key"] == status["idempotency_key"]
    assert original["acc"] == status["acc"]


def test_each_token_sub_is_its_own_scope() -> None:
    # 另一个调用方（同客户端的另一个 sub）查同一个键：桥按 caller 区分，看不到、也封存不到别人的行。
    fake = StatusBridge()
    for sub in ("user-a", "user-b"):
        ok = _client(fake, claims=base_claims(u8co_write=True, sub=sub)).post(_PATH, json=_body())
        assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["caller"] == "tool:tool-a:user-a"
    assert fake.calls[1][1]["caller"] == "tool:tool-a:user-b"


def test_caller_cannot_come_from_the_body() -> None:
    fake = StatusBridge()
    denied = _client(fake).post(_PATH, json=_body(caller="tool:other"))
    assert denied.status_code == 400
    assert fake.calls == []


def test_read_only_caller_may_ask() -> None:
    fake = StatusBridge()
    ok = _client(fake, claims=base_claims(u8co_read=True)).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text


def test_caller_without_any_claim_is_403() -> None:
    fake = StatusBridge()
    denied = _client(fake, claims=base_claims()).post(_PATH, json=_body())
    assert denied.status_code == 403
    assert fake.calls == []


def test_status_itself_does_not_take_an_idempotency_key() -> None:
    fake = StatusBridge()
    denied = _client(fake).post(_PATH, json=_body(), headers={"Idempotency-Key": _KEY})
    assert denied.status_code == 400
    assert fake.calls == []


@pytest.mark.parametrize(
    ("body", "field"),
    [
        (_auth(key="", route=_ROUTE), "key"),
        (_auth(key="has space", route=_ROUTE), "key"),
        (_auth(key="k" * 129, route=_ROUTE), "key"),
        (_auth(route=_ROUTE), "key"),
        (_body(route="/v1/co/vouchers/load"), "route"),
        (_body(route="/v1/vouchers/create"), "route"),
    ],
)
def test_bad_requests_are_400_before_the_bridge(body: dict, field: str) -> None:
    fake = StatusBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400
    assert denied.json()["error"]["field"] == field
    assert fake.calls == []


def test_executed_is_returned_with_the_api_route() -> None:
    reply = {**_OUT_EXAMPLE, "body_sha": "a" * 64, "route": "/u8co/v1/vouchers/create"}
    ok = _client(StatusBridge(reply)).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    data = ok.json()
    assert data["state"] == "executed"
    assert data["doc_id"] == "1000123"
    assert data["route"] == "/v1/co/vouchers/create"


@pytest.mark.parametrize(
    "reply",
    [
        {"ok": True, "state": "in_flight"},
        {"ok": True, "state": "indeterminate", "reason": "nonatomic"},
        {"ok": True, "state": "indeterminate", "reason": "ledger_unavailable"},
        {"ok": True, "state": "indeterminate", "reason": "store_unavailable"},
        {"ok": True, "state": "indeterminate", "reason": "outcome_unknown"},
        {"ok": True, "state": "indeterminate", "reason": "orphaned"},
        {"ok": True, "state": "indeterminate", "reason": "fence_broken"},
    ],
)
def test_other_states_pass_through(reply: dict) -> None:
    ok = _client(StatusBridge(reply)).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    assert ok.json() == reply


def test_examples_validate() -> None:
    IdemStatusIn.model_validate({**_IN_EXAMPLE, "password": "x"})
    IdemStatusOut.model_validate(_OUT_EXAMPLE)


def test_executed_from_the_file_record_keeps_its_source() -> None:
    # 台账没有行、文件记录是成功：桥答 executed（source=file，不是原子证明，也不封存）。
    reply = {
        "ok": True,
        "state": "executed",
        "source": "file",
        "atomic": False,
        "route": "/u8co/v1/vouchers/create",
        "status": 200,
        "response": {"ok": True, "type": "sale_order", "id": 1000200},
    }
    ok = _client(StatusBridge(reply)).post(_PATH, json=_body())
    assert ok.status_code == 200, ok.text
    data = ok.json()
    assert data["source"] == "file"
    assert data["atomic"] is False
    assert data["route"] == _ROUTE
    IdemStatusOut.model_validate(reply)


def test_status_fields_never_take_a_caller_from_the_request() -> None:
    caller = Caller("tool-a", "tool")
    assert status_fields(caller, _ROUTE, _KEY) == {
        "route": "/u8co/v1/vouchers/create",
        "idempotency_key": _KEY,
        "caller": "tool:tool-a",
    }


def test_openapi_describes_the_route() -> None:
    operation = _spec()["paths"][_PATH]["post"]
    assert operation["operationId"] == "coIdempotencyStatus"
    assert operation["x-u8co-access"] == "read"
    assert operation["summary"] == STATUS_SUMMARY
    assert len(STATUS_SUMMARY) <= 24
    assert len(STATUS_HELP) <= 400
    assert STATUS_HELP.count("。") <= 2
    assert not any(item.get("name") == "Idempotency-Key" for item in operation.get("parameters", []))
