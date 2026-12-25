"""U8 兼容性自检 compat/status、compat/check：转发、权限、桥的选择、响应原样放行和 OpenAPI。假桥在本机。"""

from __future__ import annotations

import json

import pytest
from tests.support import base_claims, entry
from tests.test_co_core_routes import _auth, _sealed, _Up, _wired
from tests.test_co_gate import _HEX, FakeBridge, _client
from tests.test_co_update_close_gen import _spec
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_client import BridgeRoutes, CoBridge
from u8co_api.errors import ApiError
from u8co_api.trust import OperatorRule

_STATUS = "/v1/co/compat/status"
_CHECK = "/v1/co/compat/check"
_BRIDGE_CHECK = "/v1/compat/check"

_REPLY = {
    "ok": True,
    "summary": "no_baseline",
    "checked_at": None,
    "baseline": None,
    "sections": [{"name": "signatures", "status": "new", "items": 186, "changes": 0, "error": None}],
    "databases": [
        {
            "key": "UFDATA_803_2024",
            "acc": "803",
            "year": 2024,
            "checked_at": "2026-11-28T01:02:03Z",
            "status": "new",
            "objects": 312,
            "changes": 0,
            "error": None,
        }
    ],
    "changes": [
        {"scope": "components", "key": "U8Login.clsLogin", "change": "added", "before": None, "after": {"size": 1}},
        {"scope": "patches", "key": "示例补丁", "change": "removed", "before": {"version": "1"}, "after": None},
    ],
    "changes_truncated": False,
}


def _db(acc: str | None, key: str, year: int = 2024) -> dict:
    return {"key": key, "acc": acc, "year": year, "checked_at": "2026-11-28T01:02:03Z", "status": "drift", "objects": 9,
            "changes": 1, "error": None}


# 服务器范围的结果：两个账套的库、一个服务器范围的库（没有 acc），差异和清单里各有这些库的条目。
_WIDE = dict(
    _REPLY,
    summary="drift",
    databases=[_db("801", "UFDATA_801_2024"), _db("803", "UFDATA_803_2024"), _db(None, "UFSystem")],
    changes=[
        {"scope": "patches", "key": "示例补丁", "change": "added", "before": None, "after": {"v": "1"}},
        {"scope": "db:UFDATA_801_2024", "key": "T_A", "change": "added", "before": None, "after": 1},
        {"scope": "db:UFDATA_803_2024", "key": "T_B", "change": "removed", "before": 1, "after": None},
        {"scope": "db:UFSystem", "key": "T_S", "change": "changed", "before": 1, "after": 2},
        {"scope": "db:UFDATA_999_2024", "key": "T_Z", "change": "added", "before": None, "after": 1},
    ],
)
_INVENTORY = {
    "signatures": {"a|b|c": "ok"},
    "db:UFDATA_801_2024": {"T_A": "x"},
    "db:UFDATA_803_2024": {"T_B": "y"},
    "db:UFSystem": {"T_S": "z"},
    "db:UFDATA_999_2024": {"T_Z": "w"},
    "db:UFDATA_802_2024": {"T_A": "v"},
}


class WideBridge(FakeBridge):
    """桥是服务器范围的：不管调用方是谁，都回所有账套的库。"""

    def __init__(self, truncated: bool = False) -> None:
        super().__init__()
        self.reply = dict(_WIDE, changes_truncated=truncated)

    def compat_status(self, detail: bool = False) -> dict:
        reply = dict(self.reply)
        if detail:
            reply["inventory"] = {scope: dict(items) for scope, items in _INVENTORY.items()}
        return reply

    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        return dict(self.reply)


def _scoped(bridge: FakeBridge, accounts: list[str] | None, allow: tuple[str, ...] = ("801", "803")):
    claims = base_claims(u8co_read=True)
    if accounts is not None:
        claims["u8co_accounts"] = accounts
    return _client(bridge, claims=claims, co_accounts=allow, trust=(entry(accounts_claim="u8co_accounts"),))


class CompatBridge(FakeBridge):
    """状态走 compat_status（不登录），检查走 call。"""

    def __init__(self) -> None:
        super().__init__()
        self.status_calls: list[bool] = []

    def compat_status(self, detail: bool = False) -> dict:
        self.status_calls.append(detail)
        if self.error is not None:
            raise self.error
        reply = dict(_REPLY)
        if detail:
            reply["inventory"] = {"signatures": {"a|b|c": "ok"}}
        return reply

    def call(self, path: str, payload: dict) -> dict:
        super().call(path, payload)
        return dict(_REPLY)


def _reader(fake: FakeBridge, **flags):
    return _client(fake, claims=base_claims(u8co_read=True), **flags)


# ---- compat/status ----


def test_status_passes_the_bridge_reply_through_unchanged() -> None:
    fake = CompatBridge()
    reply = _reader(fake).post(_STATUS, json={})
    assert reply.status_code == 200, reply.text
    assert reply.json() == _REPLY
    assert fake.status_calls == [False]
    assert fake.calls == []


def test_status_detail_is_forwarded_and_adds_the_inventory() -> None:
    fake = CompatBridge()
    reply = _reader(fake).post(_STATUS, json={"detail": True})
    assert reply.status_code == 200, reply.text
    assert fake.status_calls == [True]
    assert reply.json()["inventory"] == {"signatures": {"a|b|c": "ok"}}


@pytest.mark.parametrize(
    "body",
    (
        {"detail": "yes"},
        {"detail": 1},
        {"acc": "803"},
        {"operator": "op001"},
        {"password": "x"},
        {"detail": True, "x": 1},
    ),
)
def test_status_rejects_other_fields_without_calling(body: dict) -> None:
    fake = CompatBridge()
    denied = _reader(fake).post(_STATUS, json=body)
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert fake.status_calls == [] and fake.calls == []


def test_status_needs_no_account_login_or_operator_rule() -> None:
    # 与 meta 一样不带操作员：信任项的 operators 不影响它。
    fake = CompatBridge()
    rule = OperatorRule(frozenset({"op009"}), frozenset())
    client = _client(fake, claims=base_claims(u8co_read=True), trust=(entry(operators=rule),))
    assert client.post(_STATUS, json={}).status_code == 200
    assert fake.status_calls == [False]


def test_status_only_asks_the_default_bridge() -> None:
    default, routed = CompatBridge(), CompatBridge()
    client = _reader(default, co_accounts=("803", "801"))
    client.app.state.co_routes = BridgeRoutes((("routes[0]", ("801",), routed),))
    assert client.post(_STATUS, json={}).status_code == 200
    assert default.status_calls == [False]
    assert routed.status_calls == []


def test_status_is_read_only_and_gated() -> None:
    assert ACCESS["co:compat/status"] == READ
    fake = CompatBridge()
    assert _client(fake, co_enabled=False).post(_STATUS, json={}).status_code == 404
    assert _client(fake, claims=base_claims()).post(_STATUS, json={}).status_code == 403
    assert _client(fake, auth=False).post(_STATUS, json={}).status_code == 401
    assert _client(fake, co_configured=False).post(_STATUS, json={}).status_code == 503
    assert fake.status_calls == []


def test_status_transport_loss_is_unavailable_and_other_errors_pass_through() -> None:
    fake = CompatBridge()
    client = _reader(fake)
    fake.error = ApiError(504, "outcome_unknown", "结果未知")
    failed = client.post(_STATUS, json={})
    assert (failed.status_code, failed.json()["error"]["code"]) == (503, "unavailable")
    fake.error = ApiError(502, "bad_response", "桥的响应无法解析")
    failed = client.post(_STATUS, json={})
    assert (failed.status_code, failed.json()["error"]["code"]) == (502, "bad_response")
    fake.error = None
    assert client.post(_STATUS, json={}).status_code == 200


def test_status_is_signed_post_without_credentials_on_the_wire() -> None:
    with _Up() as server:
        bridge = CoBridge(server.base_url, _HEX, timeout=5)
        bridge.compat_status()
        bridge.compat_status(True)
        first, second = server.httpd.hits[-2:]
    assert first[0:2] == ("POST", "/u8co/v1/compat/status") and first[2] == b"{}"
    assert second[2] == b'{"detail":true}'


def test_status_shows_only_the_databases_of_granted_accounts() -> None:
    body = _scoped(WideBridge(), ["803"]).post(_STATUS, json={"detail": True}).json()
    assert [item["key"] for item in body["databases"]] == ["UFDATA_803_2024", "UFSystem"]
    assert [item["key"] for item in body["changes"]] == ["示例补丁", "T_B", "T_S"]
    assert set(body["inventory"]) == {"signatures", "db:UFDATA_803_2024", "db:UFSystem"}
    # 服务器范围的各段不受影响；看得到的库或服务器范围有差异时仍是 drift
    assert body["summary"] == "drift" and body["sections"] == _REPLY["sections"]


def test_status_with_all_granted_accounts_shows_every_allowed_database_but_not_unlisted_ones() -> None:
    body = _scoped(WideBridge(), ["801", "803"]).post(_STATUS, json={"detail": True}).json()
    assert [item["key"] for item in body["databases"]] == ["UFDATA_801_2024", "UFDATA_803_2024", "UFSystem"]
    assert "db:UFDATA_999_2024" not in body["inventory"]
    assert all(item["scope"] != "db:UFDATA_999_2024" for item in body["changes"])
    # 令牌没有账套声明（信任项没配）时只受 U8CO_ACCOUNTS 限制
    plain = _reader(WideBridge(), co_accounts=("801",)).post(_STATUS, json={}).json()
    assert [item["key"] for item in plain["databases"]] == ["UFDATA_801_2024", "UFSystem"]


@pytest.mark.parametrize("granted", ([], ["999"]))
def test_status_for_a_reader_without_accounts_has_no_databases(granted: list[str]) -> None:
    body = _scoped(WideBridge(), granted).post(_STATUS, json={"detail": True}).json()
    assert body["databases"] == []
    assert [item["scope"] for item in body["changes"]] == ["patches"]
    assert set(body["inventory"]) == {"signatures"}
    assert body["summary"] == "drift" and body["sections"] == _REPLY["sections"]
    empty = _reader(WideBridge(), co_accounts=()).post(_STATUS, json={}).json()
    assert empty["databases"] == [] and [item["scope"] for item in empty["changes"]] == ["patches"]


def test_ufsystem_tagged_with_a_foreign_account_stays_visible_without_the_tag() -> None:
    # 桥把最近一次探测它的登录（账套、年度）附在 UFSystem 上；它是服务器范围的库，授权别的账套的调用方也看，但不带这个标签。
    bridge = WideBridge()
    bridge.reply["databases"] = [_db("801", "UFDATA_801_2024"), _db("801", "UFSystem"), _db("803", "UFDATA_803_2024")]
    body = _scoped(bridge, ["803"]).post(_STATUS, json={"detail": True}).json()
    assert [item["key"] for item in body["databases"]] == ["UFSystem", "UFDATA_803_2024"]
    system = body["databases"][0]
    assert (system["acc"], system["year"]) == (None, None) and system["status"] == "drift"
    assert "db:UFSystem" in body["inventory"] and "db:UFDATA_801_2024" not in body["inventory"]
    assert any(item["scope"] == "db:UFSystem" for item in body["changes"])
    # 没有任何可用账套的调用方连 UFSystem 也看不到
    none = _scoped(bridge, [], ("801", "803")).post(_STATUS, json={"detail": True}).json()
    assert none["databases"] == [] and "db:UFSystem" not in none["inventory"]


def test_ufsystem_key_is_recognised_in_any_case() -> None:
    bridge = WideBridge()
    bridge.reply["databases"] = [_db("801", "ufsystem"), _db("801", "UFDATA_801_2024")]
    bridge.reply["changes"] = [{"scope": "db:UFSYSTEM", "key": "T", "change": "added", "before": None, "after": 1}]
    body = _scoped(bridge, ["803"]).post(_STATUS, json={}).json()
    assert [(item["key"], item["acc"]) for item in body["databases"]] == [("ufsystem", None)]
    assert [item["scope"] for item in body["changes"]] == ["db:UFSYSTEM"]


def test_an_ordinary_database_without_an_account_is_hidden() -> None:
    bridge = WideBridge()
    bridge.reply["databases"] = [_db(None, "UFDATA_802_2024"), _db("803", "UFDATA_803_2024")]
    bridge.reply["changes"] = [
        {"scope": "db:UFDATA_802_2024", "key": "T_A", "change": "added", "before": None, "after": 1},
        {"scope": "db:UFDATA_803_2024", "key": "T_B", "change": "added", "before": None, "after": 1},
    ]
    body = _scoped(bridge, ["803"]).post(_STATUS, json={"detail": True}).json()
    assert [item["key"] for item in body["databases"]] == ["UFDATA_803_2024"]
    assert [item["scope"] for item in body["changes"]] == ["db:UFDATA_803_2024"]
    # 夹具里的 UFSystem 清单是服务器范围的，有任一授权账套即可见；没有 acc 的库的清单被去掉
    assert "db:UFDATA_802_2024" not in body["inventory"]
    assert set(body["inventory"]) == {"signatures", "db:UFDATA_803_2024", "db:UFSystem"}


def test_null_inventory_scopes_for_a_visible_database_and_a_failed_section_pass() -> None:
    class Failing(WideBridge):
        def compat_status(self, detail: bool = False) -> dict:
            reply = super().compat_status(detail)
            reply["inventory"] = {"signatures": None, "db:UFDATA_803_2024": None, "db:UFDATA_801_2024": None, "patches": {}}
            reply["inventory_truncated"] = True
            return reply

    reply = _scoped(Failing(), ["803"]).post(_STATUS, json={"detail": True})
    assert reply.status_code == 200, reply.text
    body = reply.json()
    assert body["inventory"] == {"signatures": None, "db:UFDATA_803_2024": None, "patches": {}}
    assert body["inventory_truncated"] is True


def _hidden_drift(**over: object) -> WideBridge:
    """差异只在 801 账套库，其余都没有差异。"""
    bridge = WideBridge()
    bridge.reply.update(
        baseline={"accepted_at": "2026-01-01T00:00:00Z", "note": ""},
        sections=[{"name": "signatures", "status": "ok", "items": 3, "changes": 0, "error": None}],
        databases=[_db("801", "UFDATA_801_2024"), dict(_db("803", "UFDATA_803_2024"), status="ok", changes=0)],
        changes=[{"scope": "db:UFDATA_801_2024", "key": "T_A", "change": "added", "before": None, "after": 1}],
    )
    bridge.reply.update(over)
    return bridge


def _summary(bridge: FakeBridge, *accounts: str) -> str:
    return _scoped(bridge, list(accounts), ("801", "803")).post(_STATUS, json={}).json()["summary"]


def test_status_summary_does_not_show_a_change_in_an_account_set_the_caller_cannot_see() -> None:
    assert _summary(_hidden_drift(), "803") == "ok"
    assert _summary(_hidden_drift()) == "ok"
    assert _summary(_hidden_drift(), "801") == "drift"
    assert _summary(_hidden_drift(baseline=None), "803") == "no_baseline"
    failed = _hidden_drift()
    failed.reply["sections"][0].update(status="unknown", error="探测出错")
    assert _summary(failed, "803") == "unknown"
    unreadable = _hidden_drift()
    unreadable.reply["sections"][0]["error"] = "compat 下的文件读写不了"
    assert _summary(unreadable, "803") == "unknown"
    probe = _hidden_drift()
    probe.reply["databases"][1].update(status="unknown", error="探测出错")
    assert _summary(probe, "803") == "ok"


def test_status_summary_stays_drift_for_a_server_side_difference() -> None:
    bridge = _hidden_drift()
    bridge.reply["sections"][0].update(status="drift", changes=1)
    assert _summary(bridge, "803") == "drift"
    pending = _hidden_drift()
    pending.reply["summary"] = "pending"
    assert _summary(pending, "803") == "pending"


def test_status_passes_the_recorded_count() -> None:
    assert _summary(_hidden_drift(recorded=7), "803") == "ok"
    body = _scoped(_hidden_drift(recorded=7), ["803"]).post(_STATUS, json={}).json()
    assert body["recorded"] == 7


def test_status_keeps_the_bridges_truncation_flag() -> None:
    assert _scoped(WideBridge(True), ["803"]).post(_STATUS, json={}).json()["changes_truncated"] is True
    assert _scoped(WideBridge(False), ["803"]).post(_STATUS, json={}).json()["changes_truncated"] is False


# ---- compat/check ----


def test_check_forwards_the_sealed_login_fields() -> None:
    with _Up() as server:
        client = _wired(server.base_url)
        reply = client.post(_CHECK, json=_auth())
        assert reply.status_code == 200, reply.text
        method, seen, raw = server.httpd.hits[-1]
        sent = json.loads(raw)
    assert (method, seen) == ("POST", "/u8co" + _BRIDGE_CHECK)
    assert set(sent) == _sealed()


def test_check_response_keeps_nulls_and_extra_fields() -> None:
    class Bridge(CompatBridge):
        def call(self, path: str, payload: dict) -> dict:
            super().call(path, payload)
            return dict(_REPLY, extra=1)

    body = _client(Bridge()).post(_CHECK, json=_auth()).json()
    assert body["baseline"] is None and body["checked_at"] is None
    assert body["changes"][0]["before"] is None
    assert body["changes"][1]["after"] is None
    assert body["databases"][0]["acc"] == "803"
    assert body["extra"] == 1


@pytest.mark.parametrize("body", (_auth(year="24"), _auth(detail=True), _auth(operator="bad op")))
def test_check_invalid_body_does_not_call(body: dict) -> None:
    fake = CompatBridge()
    denied = _client(fake).post(_CHECK, json=body)
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


def test_check_is_a_gated_read_on_read_only_accounts_too() -> None:
    assert ACCESS["co:compat/check"] == READ
    fake = CompatBridge()
    body = _auth()
    assert _client(fake, co_enabled=False).post(_CHECK, json=body).status_code == 404
    assert _client(fake, claims=base_claims()).post(_CHECK, json=body).status_code == 403
    outside = _client(fake).post(_CHECK, json=dict(body, acc="001"))
    assert outside.json()["error"]["code"] == "account_not_allowed"
    assert fake.calls == []
    reader = _reader(fake, read_only_accounts=("803",)).post(_CHECK, json=body)
    assert reader.status_code == 200, reader.text
    assert fake.calls[-1][0] == _BRIDGE_CHECK
    # 不是写路由：没有写入策略分类，也不带 caller。
    assert "caller" not in fake.calls[-1][1]


def test_check_returns_only_the_checked_accounts_databases() -> None:
    body = _client(WideBridge(), co_accounts=("801", "803")).post(_CHECK, json=_auth()).json()
    assert [item["key"] for item in body["databases"]] == ["UFDATA_803_2024", "UFSystem"]
    assert [item["key"] for item in body["changes"]] == ["示例补丁", "T_B", "T_S"]
    assert body["summary"] == "drift"
    other = _client(WideBridge(), co_accounts=("801", "803")).post(_CHECK, json=_auth(acc="801")).json()
    assert [item["key"] for item in other["databases"]] == ["UFDATA_801_2024", "UFSystem"]


def test_check_does_not_accept_an_idempotency_key() -> None:
    fake = CompatBridge()
    denied = _client(fake).post(_CHECK, json=_auth(), headers={"Idempotency-Key": "k1"})
    assert denied.status_code == 400
    assert fake.calls == []


def test_check_is_routed_per_account_and_obeys_the_operator_rule() -> None:
    default, routed = CompatBridge(), CompatBridge()
    client = _reader(default, co_accounts=("803", "801"))
    client.app.state.co_routes = BridgeRoutes((("routes[0]", ("801",), routed),))
    assert client.post(_CHECK, json=_auth(acc="801")).status_code == 200
    assert (len(routed.calls), len(default.calls)) == (1, 0)
    rule = OperatorRule(frozenset({"op009"}), frozenset())
    denied = _client(default, trust=(entry(operators=rule),)).post(_CHECK, json=_auth())
    assert denied.status_code == 403
    assert denied.json()["error"]["code"] == "operator_forbidden"
    assert len(default.calls) == 0


def test_check_bridge_errors_keep_their_codes() -> None:
    fake = CompatBridge()
    client = _reader(fake)
    fake.error = ApiError(503, "busy_timeout", "探测超过预算")
    failed = client.post(_CHECK, json=_auth())
    assert (failed.status_code, failed.json()["error"]["code"]) == (503, "busy_timeout")
    fake.error = ApiError(403, "no_permission", "需要账套主管")
    failed = client.post(_CHECK, json=_auth())
    assert (failed.status_code, failed.json()["error"]["code"]) == (403, "no_permission")


# ---- OpenAPI ----


def test_openapi_documents_both_routes() -> None:
    paths = _spec()["paths"]
    status, check = paths[_STATUS]["post"], paths[_CHECK]["post"]
    assert (status["operationId"], check["operationId"]) == ("coCompatStatus", "coCompatCheck")
    assert status["x-u8co-access"] == check["x-u8co-access"] == "read"
    assert "权限：只读" in status["description"] and "权限：只读" in check["description"]
    assert "账套主管" in check["description"]
    ref = status["requestBody"]["content"]["application/json"]["schema"]["$ref"]
    assert ref.endswith("/CompatStatusIn")
    schemas = _spec()["components"]["schemas"]
    assert set(schemas["CompatStatusIn"]["properties"]) == {"detail"}
    assert "password" not in schemas["CompatStatusIn"]["properties"]
    assert {"acc", "operator", "password"} <= set(schemas["CompatCheckIn"]["properties"])


# ---- /v1/co/health 带出桥的自检摘要 ----


class HealthBridge(FakeBridge):
    def __init__(self, **extra: object) -> None:
        super().__init__()
        self.extra = extra

    def health(self) -> dict:
        return {"ok": True, "version": "test", **self.extra}

    probe = health


_SUMMARY = {"compat": "drift", "compat_changes": 3, "compat_checked_at": "2026-11-28T01:02:03Z"}


def test_health_passes_the_compat_summary_through() -> None:
    reply = _reader(HealthBridge(**_SUMMARY)).get("/v1/co/health")
    assert reply.status_code == 200, reply.text
    assert reply.json() == {"ok": True, "version": "test", **_SUMMARY}


def test_health_omits_a_missing_or_unrecognised_summary() -> None:
    assert _reader(HealthBridge()).get("/v1/co/health").json() == {"ok": True, "version": "test"}
    odd = HealthBridge(compat="weird", compat_changes=-1, compat_checked_at=5)
    assert _reader(odd).get("/v1/co/health").json() == {"ok": True, "version": "test"}
    flag = HealthBridge(compat="ok", compat_changes=True, compat_checked_at="")
    assert _reader(flag).get("/v1/co/health").json() == {"ok": True, "version": "test", "compat": "ok"}


def test_health_shows_each_routed_bridges_summary() -> None:
    client = _reader(HealthBridge(compat="ok"), co_accounts=("803", "801"))
    client.app.state.co_routes = BridgeRoutes((("routes[0]", ("801",), HealthBridge(**_SUMMARY)),))
    body = client.get("/v1/co/health").json()
    assert body["compat"] == "ok"
    assert body["routes"] == [{"route": "routes[0]", "accounts": ["801"], "ok": True, "version": "test", **_SUMMARY}]
