"""测试账套维护路由（/v1/co/accounts/*）：维护类权限开关、入参校验、桥转发、专用密钥签名、错误映射与 OpenAPI 元数据。"""

from __future__ import annotations

from typing import Any

import pytest
from tests.support import base_claims, entry, make_client
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_bridge import to_api_error
from u8co_api.co_client import ACCOUNT_DRY_RUN_TIMEOUT, CoBridge
from u8co_api.co_crypto import SignedRequest, derive_keys, sign
from u8co_api.errors import ApiError
from u8co_api.trust import parse_entry


_DEFAULT_REPLIES: dict[str, dict[str, Any]] = {
    "/v1/accounts/copy": {
        "ok": True,
        "action": "copy",
        "source": "801",
        "target": "802",
        "job_id": "copy_802_20261215120000_abcd1234",
        "status": "running",
    },
    "/v1/accounts/refresh": {
        "ok": True,
        "action": "refresh",
        "target": "802",
        "job_id": "refresh_802_20261215120000_abcd1234",
        "status": "running",
    },
    "/v1/accounts/delete": {
        "ok": True,
        "action": "delete",
        "target": "802",
        "job_id": "delete_802_20261215120000_abcd1234",
        "status": "running",
    },
    "/v1/accounts/cleanup": {
        "ok": True,
        "action": "cleanup",
        "target": "802",
        "source_job_id": "copy_802_20261215120000_abcd1234",
        "job_id": "cleanup_802_20261215120500_ef012345",
        "status": "running",
    },
    "/v1/accounts/adopt": {
        "ok": True,
        "target": "802",
        "source": "801",
        "name": "【测试】802 示例公司",
        "data_db": "UFDATA_802_2024",
        "meta_db": "UFMeta_802",
        "marker_table": "UFDATA_802_2024.dbo.u8co_test_account",
        "adopted_at": "2026-12-15T00:00:00Z",
        "provenance": {
            "kind": "adopt_restore_history",
            "restore_history_id": 1001,
            "source_database": "UFDATA_801_2024",
        },
    },
    "/v1/accounts/list": {
        "ok": True,
        "items": [
            {
                "number": "802",
                "name": "【测试】802 示例公司",
                "source": "801",
                "begin_year": 2024,
                "copied_at": "2026-12-15T00:00:00Z",
                "updated_at": "2026-12-15T00:00:00Z",
                "created_by": "tool:tool-a",
                "provenance_kind": "copy",
                "data_db": "UFDATA_802_2024",
                "meta_db": "UFMeta_802",
                "size_mb": 512,
            }
        ],
    },
    "/v1/accounts/jobs/copy_802_20261215120000_abcd1234": {
        "ok": True,
        "id": "copy_802_20261215120000_abcd1234",
        "action": "copy",
        "status": "succeeded",
        "source": "801",
        "target": "802",
        "created_at": "2026-12-15T00:00:00Z",
        "updated_at": "2026-12-15T00:01:00Z",
        "finished_at": "2026-12-15T00:01:00Z",
        "last_completed_step": "cleanup_temp_backups",
        "steps": [{"name": "preflight", "status": "succeeded", "duration_ms": 120}],
        "artifacts": {"databases": ["UFDATA_802_2024", "UFMeta_802"], "backup_files": [], "ufsystem_registered": True},
    },
}


class _AccountBridge(FakeBridge):
    def __init__(self) -> None:
        super().__init__()
        self.posts: list[tuple[str, dict[str, Any]]] = []
        self.gets: list[str] = []
        self.replies: dict[str, dict[str, Any]] = dict(_DEFAULT_REPLIES)

    def account_post(self, suffix: str, payload: dict[str, Any]) -> dict[str, Any]:
        self.posts.append((suffix, payload))
        if self.error is not None:
            raise self.error
        return self.replies[suffix]

    def account_get(self, suffix: str) -> dict[str, Any]:
        self.gets.append(suffix)
        if self.error is not None:
            raise self.error
        return self.replies[suffix]


def _maint_client(bridge: _AccountBridge | None = None, claims: dict | None = None):
    return _client(
        bridge or _AccountBridge(),
        claims=claims or base_claims(u8co_read=True),
        trust=(entry(account_ops=True),),
    )


@pytest.mark.parametrize(
    ("method", "path", "body"),
    [
        ("POST", "/v1/co/accounts/copy", {"source": "801", "target": "802"}),
        ("POST", "/v1/co/accounts/refresh", {"target": "802"}),
        ("POST", "/v1/co/accounts/delete", {"target": "802"}),
        ("POST", "/v1/co/accounts/cleanup", {"job_id": "copy_802_20261215120000_abcd1234"}),
        ("POST", "/v1/co/accounts/adopt", {"target": "802", "source": "801", "confirm": "802"}),
        ("GET", "/v1/co/accounts/list", None),
        ("GET", "/v1/co/accounts/jobs/copy_802_20261215120000_abcd1234", None),
    ],
)
def test_account_ops_require_dedicated_trust_flag(method: str, path: str, body: dict | None) -> None:
    bridge = _AccountBridge()
    claims = base_claims(u8co_write=True, u8co_read=True, account_ops=True)
    plain = _client(bridge, claims=claims, trust=(entry(stats=True),))
    denied = plain.request(method, path, json=body) if body is not None else plain.request(method, path)
    assert denied.status_code == 403 and denied.json()["error"]["code"] == "forbidden"
    assert bridge.posts == [] and bridge.gets == []

    bare = _maint_client(bridge, claims=base_claims())
    denied2 = bare.request(method, path, json=body) if body is not None else bare.request(method, path)
    assert denied2.status_code == 403

    ok = _maint_client(bridge, claims=base_claims(u8co_read=True))
    reply = ok.request(method, path, json=body) if body is not None else ok.request(method, path)
    assert reply.status_code == 200, reply.text


def test_copy_refresh_delete_cleanup_adopt_forward_caller_and_no_password() -> None:
    bridge = _AccountBridge()
    client = _maint_client(bridge)
    resp1 = client.post(
        "/v1/co/accounts/copy",
        json={"source": "801", "target": "802", "name": "【测试】802 示例公司", "keep_operators": ["op001"]},
    )
    assert resp1.status_code == 200 and resp1.json()["job_id"] == "copy_802_20261215120000_abcd1234"
    suffix, sent = bridge.posts[0]
    assert suffix == "/v1/accounts/copy" and sent["caller"] == "tool:tool-a"
    assert "password" not in sent and sent["keep_operators"] == ["op001"]

    resp2 = client.post("/v1/co/accounts/refresh", json={"target": "802", "keep_operators": ["op002"]})
    assert resp2.status_code == 200 and bridge.posts[1][0] == "/v1/accounts/refresh"

    resp3 = client.post("/v1/co/accounts/delete", json={"target": "802"})
    assert resp3.status_code == 200 and bridge.posts[2][0] == "/v1/accounts/delete"

    resp4 = client.post("/v1/co/accounts/cleanup", json={"job_id": "copy_802_20261215120000_abcd1234"})
    assert resp4.status_code == 200 and bridge.posts[3][0] == "/v1/accounts/cleanup"
    assert resp4.json()["source_job_id"] == "copy_802_20261215120000_abcd1234"

    resp5 = client.post("/v1/co/accounts/adopt", json={"target": "802", "source": "801", "confirm": "802"})
    assert resp5.status_code == 200 and resp5.json()["provenance"]["kind"] == "adopt_restore_history"


def test_dry_run_returns_rowcount_ok_and_maps_transport_unknown() -> None:
    bridge = _AccountBridge()
    bridge.replies["/v1/accounts/copy"] = {
        "ok": True,
        "dry_run": True,
        "action": "copy",
        "source": "801",
        "target": "802",
        "rowcount_ok": True,
        "plan": {"action": "copy", "target": "802"},
        "steps": [{"name": "preflight", "status": "succeeded", "duration_ms": 10}],
    }
    client = _maint_client(bridge)
    reply = client.post("/v1/co/accounts/copy?dry_run=true", json={"source": "801", "target": "802"})
    assert reply.status_code == 200, reply.text
    assert reply.json()["dry_run"] is True and reply.json()["rowcount_ok"] is True
    assert bridge.posts[0][1]["dry_run"] is True

    bridge.error = ApiError(504, "outcome_unknown", "断连")
    lost = client.post("/v1/co/accounts/copy?dry_run=true", json={"source": "801", "target": "802"})
    assert lost.status_code == 503 and lost.json()["error"]["code"] == "unavailable"


def test_api_refuses_readonly_target_and_allows_non_readonly_lane_in_co_accounts() -> None:
    bridge = _AccountBridge()
    client = _client(
        bridge,
        claims=base_claims(u8co_read=True),
        trust=(entry(account_ops=True),),
        co_accounts=("801", "802"),
        read_only_accounts=("801",),
    )
    for path, body in (
        ("/v1/co/accounts/copy", {"source": "802", "target": "801"}),
        ("/v1/co/accounts/refresh", {"target": "801"}),
        ("/v1/co/accounts/delete", {"target": "801"}),
        ("/v1/co/accounts/adopt", {"target": "801", "source": "802", "confirm": "801"}),
    ):
        denied = client.post(path, json=body)
        assert denied.status_code == 403 and denied.json()["error"]["code"] == "account_protected", path
    assert bridge.posts == []

    # 测试通道 802 同时位于 U8CO_ACCOUNTS（非只读），API 不应拦截，交由桥按 testAccounts / accountOps.targets 核验。
    for path, body in (
        ("/v1/co/accounts/copy", {"source": "801", "target": "802"}),
        ("/v1/co/accounts/refresh", {"target": "802"}),
        ("/v1/co/accounts/delete", {"target": "802"}),
        ("/v1/co/accounts/adopt", {"target": "802", "source": "801", "confirm": "802"}),
    ):
        ok = client.post(path, json=body)
        assert ok.status_code == 200, (path, ok.text)
    assert len(bridge.posts) == 4


def test_validation_rejects_bad_inputs() -> None:
    client = _maint_client()
    assert client.post("/v1/co/accounts/copy", json={"source": "801", "target": "801"}).status_code == 400
    assert client.post("/v1/co/accounts/copy", json={"source": "80", "target": "802"}).status_code == 400
    assert client.post("/v1/co/accounts/copy", json={"source": "801", "target": "802", "extra": 1}).status_code == 400
    assert client.post("/v1/co/accounts/cleanup", json={"job_id": "bad"}).status_code == 400
    assert client.post("/v1/co/accounts/adopt", json={"target": "802", "source": "801", "confirm": "803"}).status_code == 400
    assert client.get("/v1/co/accounts/jobs/bad").status_code == 400


def test_bridge_error_codes_map_cleanly() -> None:
    for code, status in (
        ("account_protected", 403),
        ("account_not_marked", 403),
        ("account_exists", 409),
        ("lane_busy", 409),
        ("job_busy", 409),
        ("rowcount_mismatch", 409),
        ("name_prefix_mismatch", 409),
        ("adopt_unverified", 409),
        ("insufficient_disk", 409),
        ("lock_timeout", 503),
        ("deadlock", 503),
        ("unavailable", 503),
    ):
        err = to_api_error(status, {"ok": False, "code": code, "message": "测试错误"})
        assert (err.status, err.code) == (status, code)

    no_seed = to_api_error(
        503,
        {
            "ok": False,
            "code": "unavailable",
            "message": "尚未获取 U8 数据库连接，无法执行账套维护",
            "hint": "需先有一次 U8 登录",
        },
    )
    assert (no_seed.status, no_seed.code, no_seed.hint) == (503, "unavailable", "需先有一次 U8 登录")


def test_account_ops_propagates_503_unavailable_hint() -> None:
    bridge = _AccountBridge()
    err = ApiError(503, "unavailable", "尚未获取 U8 数据库连接，无法执行账套维护")
    err.hint = "需先有一次 U8 登录"
    bridge.error = err
    client = _maint_client(bridge)
    reply = client.post("/v1/co/accounts/copy", json={"source": "801", "target": "802"})
    assert reply.status_code == 503
    out = reply.json()["error"]
    assert out["code"] == "unavailable" and out["hint"] == "需先有一次 U8 登录"

    listed = client.get("/v1/co/accounts/list")
    assert listed.status_code == 503 and listed.json()["error"]["hint"] == "需先有一次 U8 登录"


def test_account_post_uses_extended_timeout_for_dry_run() -> None:
    bridge = CoBridge("http://127.0.0.1:9/u8co", "0" * 64, timeout=90)
    bridge.set_account_ops_secret("f" * 64)
    seen_timeouts: list[float] = []

    def fake_send(_method: str, _path: str, _body: bytes | None, _headers: dict[str, str], timeout: float):
        seen_timeouts.append(timeout)
        return 200, b'{"ok":true}', None

    bridge._send = fake_send  # type: ignore[method-assign]
    bridge.account_post("/v1/accounts/copy", {"source": "801", "target": "802"})
    bridge.account_post("/v1/accounts/copy", {"source": "801", "target": "802", "dry_run": True})
    assert seen_timeouts == [90, ACCOUNT_DRY_RUN_TIMEOUT]


def test_account_ops_requires_dedicated_secret_without_main_key_fallback() -> None:
    bridge = CoBridge("http://127.0.0.1:9/u8co", "0" * 64)
    called: list[str] = []

    def fake_send(_method: str, path: str, _body: bytes | None, _headers: dict[str, str], _timeout: float):
        called.append(path)
        return 200, b'{"ok":true}', None

    bridge._send = fake_send  # type: ignore[method-assign]
    for fn in (
        lambda: bridge.account_post("/v1/accounts/copy", {"source": "801", "target": "802"}),
        lambda: bridge.account_get("/v1/accounts/list"),
    ):
        with pytest.raises(ApiError) as exc_info:
            fn()
        err = exc_info.value
        assert (err.status, err.code, err.hint) == (503, "unavailable", "未配置 U8CO_ACCOUNT_OPS_SECRET_FILE")
    assert called == []


def test_dedicated_account_ops_secret_signs_account_routes_only() -> None:
    base_secret = "0" * 64
    acct_secret = "f" * 64
    bridge = CoBridge("http://127.0.0.1:9/u8co", base_secret)
    bridge.set_account_ops_secret(acct_secret)
    captured: list[tuple[str, str, bytes | None, dict[str, str]]] = []

    def fake_send(method: str, path: str, body: bytes | None, headers: dict[str, str], _timeout: float):
        captured.append((method, path, body, dict(headers)))
        return 200, b'{"ok":true,"items":[]}', None

    bridge._send = fake_send  # type: ignore[method-assign]
    bridge.account_get("/v1/accounts/list")
    method, path, body, headers = captured[0]
    k_acct_mac, _ = derive_keys(acct_secret)
    expected = sign(k_acct_mac, SignedRequest(method, path, body or b"", headers["X-U8co-Ts"], headers["X-U8co-Nonce"]))
    assert headers["X-U8co-Sig"] == expected


def test_trust_entry_parses_account_ops_flag() -> None:
    item = {
        "name": "maint",
        "issuer": "https://idp.example.com",
        "audience": "u8co-api",
        "account_ops": True,
    }
    parsed = parse_entry(item)
    assert parsed.account_ops is True
    with pytest.raises(SystemExit):
        parse_entry({**item, "account_ops": "true"})


def test_openapi_marks_account_ops_access_level() -> None:
    spec = make_client().get("/v1/openapi.json").json()
    for method, path in (
        ("post", "/v1/co/accounts/copy"),
        ("post", "/v1/co/accounts/refresh"),
        ("post", "/v1/co/accounts/delete"),
        ("post", "/v1/co/accounts/cleanup"),
        ("post", "/v1/co/accounts/adopt"),
        ("get", "/v1/co/accounts/list"),
        ("get", "/v1/co/accounts/jobs/{id}"),
    ):
        op = spec["paths"][path][method]
        assert op["x-u8co-access"] == "account_ops"
        assert "权限：账套维护" in op["description"]
    for path in (
        "/v1/co/accounts/copy",
        "/v1/co/accounts/refresh",
        "/v1/co/accounts/delete",
        "/v1/co/accounts/cleanup",
    ):
        op = spec["paths"][path]["post"]
        qnames = {p["name"] for p in op.get("parameters", []) if p.get("in") == "query"}
        assert "dry_run" in qnames, path
