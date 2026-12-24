"""复合写入 POST /v1/co/transactions：幂等键、预演、转发、响应塑形、桥错误透传与限流扣次。"""

from __future__ import annotations

import pytest
from tests.compose_support import _CREATE_SO, _URL, _VERIFY_SO, _req
from tests.test_co_gate import FakeBridge, _client, _login
from u8co_api.co_bridge import COMPOSE_BRIDGE_PATH, to_api_error
from u8co_api.errors import DEFAULT_HINTS
from u8co_api.limit import Limit, charge_all


def test_idempotency_key_and_envelope_forwarded_for_whole_request() -> None:
    fake = FakeBridge()
    ok = _client(fake).post(
        _URL,
        json=_req([_CREATE_SO, _VERIFY_SO], date="2026-09-27"),
        headers={"Idempotency-Key": "cmp-key-1"},
    )
    assert ok.status_code == 200, ok.text
    assert len(fake.calls) == 1
    bridge_path, sent = fake.calls[0]
    assert bridge_path == "/v1/transactions"
    assert sent["acc"] == "803"
    assert sent["date"] == "2026-09-27"
    assert sent["year"] == "2026"
    assert sent["idempotency_key"] == "cmp-key-1"
    assert sent["caller"] == "tool:tool-a"
    assert sent["caller_trust"] == "tool"
    assert "dry_run" not in sent
    assert sent["steps"] == [
        {"path": "vouchers/create", "as": "so", "body": _CREATE_SO["body"]},
        {"path": "vouchers/verify", "body": _VERIFY_SO["body"]},
    ]
    assert ok.json()["steps"][0]["as"] == "so"
    assert "as" not in ok.json()["steps"][1]


def test_dry_run_forwarded_and_rejects_idempotency_key() -> None:
    fake = FakeBridge()
    client = _client(fake)
    denied = client.post(_URL, json=_req([_CREATE_SO], dry_run=True), headers={"Idempotency-Key": "cmp-dry-1"})
    assert denied.status_code == 400
    assert denied.json()["error"]["field"] == "dry_run"
    assert fake.calls == []

    ok = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO], dry_run=True))
    assert ok.status_code == 200, ok.text
    data = ok.json()
    assert data["ok"] is True
    assert data["dry_run"] == "rollback"
    assert len(data["steps"]) == 2
    assert data["steps"][0]["as"] == "so"
    assert fake.calls[0][0] == "/v1/transactions"
    assert fake.calls[0][1]["dry_run"] is True


def test_dry_run_without_rollback_marker_is_504_outcome_unknown() -> None:
    class _BadDryBridge(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            self.calls.append((path, dict(payload)))
            return {"ok": True, "steps": [{"path": "vouchers/create", "result": {"ok": True}}]}

    res = _client(_BadDryBridge()).post(_URL, json=_req([_CREATE_SO], dry_run=True))
    assert res.status_code == 504
    assert res.json()["error"]["code"] == "outcome_unknown"


def test_non_dry_with_dry_run_marker_is_504_outcome_unknown() -> None:
    class _UnexpectedDryBridge(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            self.calls.append((path, dict(payload)))
            return {"ok": True, "dry_run": "rollback", "steps": [{"path": "vouchers/create", "result": {"ok": True}}]}

    res = _client(_UnexpectedDryBridge()).post(_URL, json=_req([_CREATE_SO]))
    assert res.status_code == 504
    assert res.json()["error"]["code"] == "outcome_unknown"


def test_step_out_model_mismatch_returns_raw_result_never_502(caplog) -> None:
    raw_step = {"ok": True, "id": "not-an-int", "unexpected_only": "keep-me"}

    class _DriftBridge(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            self.calls.append((path, dict(payload)))
            return {"ok": True, "steps": [{"path": "vouchers/create", "as": "so", "result": raw_step}]}

    with caplog.at_level("WARNING", logger="u8co.api"):
        res = _client(_DriftBridge()).post(_URL, json=_req([_CREATE_SO]))
    assert res.status_code == 200, res.text
    assert res.json()["steps"][0]["result"] == raw_step
    assert any("out_model" in rec.message for rec in caplog.records)


def test_non_dry_invalid_top_level_shape_returns_raw_and_dry_is_502(caplog) -> None:
    raw = {"ok": True, "steps": "not-a-list", "created_id": 99, "note": "已提交原样返回"}

    class _BrokenTopBridge(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            self.calls.append((path, dict(payload)))
            if payload.get("dry_run"):
                return {"ok": True, "dry_run": "rollback", "steps": "not-a-list"}
            return dict(raw)

    with caplog.at_level("WARNING", logger="u8co.api"):
        res = _client(_BrokenTopBridge()).post(_URL, json=_req([_CREATE_SO]))
    assert res.status_code == 200, res.text
    assert res.headers["content-type"].startswith("application/json")
    assert "已提交原样返回" in res.text
    assert res.json() == raw
    assert any("CoComposeOut" in rec.message for rec in caplog.records)

    dry_res = _client(_BrokenTopBridge()).post(_URL, json=_req([_CREATE_SO], dry_run=True))
    assert dry_res.status_code == 502
    assert dry_res.json()["error"]["code"] == "bad_response"


def test_step_results_are_shaped_with_route_out_model() -> None:
    class _ExtraBridge(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            self.calls.append((path, dict(payload)))
            return {
                "ok": True,
                "steps": [
                    {
                        "path": "vouchers/create",
                        "as": "so",
                        "result": {
                            "ok": True,
                            "type": "sale_order",
                            "id": 9,
                            "code": "SO-9",
                            "state": {"verified": False, "verifier": "", "verified_at": ""},
                            "_bridge_internal": "drop-me",
                            "warnings": None,
                        },
                    }
                ],
            }

    res = _client(_ExtraBridge()).post(_URL, json=_req([_CREATE_SO]))
    assert res.status_code == 200, res.text
    step_res = res.json()["steps"][0]["result"]
    assert step_res["id"] == 9
    assert "_bridge_internal" not in step_res
    assert "warnings" not in step_res


def test_bridge_compose_error_passes_step_path_and_rolled_back() -> None:
    fake = FakeBridge()
    fake.error = to_api_error(
        400,
        {"ok": False, "code": "not_composable", "message": "该步骤不支持复合写入", "step": 1, "path": "gl/options", "rolled_back": True},
        bridge_path=COMPOSE_BRIDGE_PATH,
    )
    res = _client(fake).post(_URL, json=_req([_CREATE_SO, {"path": "gl/options", "body": {"items": {"bCashCode": True}}}]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "not_composable"
    assert err["step"] == 1
    assert err["path"] == "gl/options"
    assert err["rolled_back"] is True

    cap = to_api_error(
        503,
        {"ok": False, "code": "compose_time_cap", "message": "复合写入超时", "step": 1, "path": "vouchers/verify", "rolled_back": True},
        bridge_path=COMPOSE_BRIDGE_PATH,
    )
    assert (cap.status, cap.code, cap.step, cap.path, cap.rolled_back, cap.retry_after) == (
        503,
        "compose_time_cap",
        1,
        "vouchers/verify",
        True,
        5,
    )

    # 非复合桥路径不透传 step/path/rolled_back，保持既有错误体不变。
    other = to_api_error(
        400,
        {"ok": False, "code": "bad_request", "message": "错", "step": 1, "path": "vouchers/create", "rolled_back": True},
        bridge_path="/v1/vouchers/create",
    )
    assert (other.step, other.path, other.rolled_back) == (None, None, None)
    assert "compose_self_block" in DEFAULT_HINTS
    rolled_504 = to_api_error(
        504,
        {"ok": False, "code": "outcome_unknown", "message": "回读失败", "step": 0, "path": "vouchers/verify", "rolled_back": True},
        bridge_path=COMPOSE_BRIDGE_PATH,
    )
    assert rolled_504.rolled_back is True
    assert rolled_504.hint is not None and "回滚" in rolled_504.hint


def test_failed_preview_passes_the_number_warning() -> None:
    body = {"ok": False, "code": "u8_rejected", "message": "U8 拒绝", "step": 1, "path": "vouchers/create", "rolled_back": True}
    fake = FakeBridge()
    fake.error = to_api_error(409, {**body, "warnings": ["number_may_skip", 7, "不是码"]}, bridge_path=COMPOSE_BRIDGE_PATH)
    res = _client(fake).post(_URL, json=_req([_CREATE_SO]))
    assert res.status_code == 409, res.text
    assert res.json()["error"]["warnings"] == ["number_may_skip"]
    for bad in (None, [], "number_may_skip", ["不是码"]):
        assert to_api_error(409, {**body, "warnings": bad}, bridge_path=COMPOSE_BRIDGE_PATH).warnings is None
    assert to_api_error(409, {**body, "warnings": ["number_may_skip"]}, bridge_path="/v1/vouchers/create").warnings is None


def test_idempotency_get_preserves_compose_error_fields() -> None:
    class _IdemBridge(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            self.calls.append((path, dict(payload)))
            return {
                "ok": True,
                "found": True,
                "state": "outcome_unknown",
                "status": 504,
                "response": {
                    "ok": False,
                    "code": "outcome_unknown",
                    "message": "事务断开",
                    "step": 1,
                    "path": "vouchers/verify",
                    "rolled_back": False,
                },
            }

    res = _client(_IdemBridge()).post(
        "/v1/co/idempotency/get",
        json=_login(path=_URL, key="cmp-idem-err-1"),
    )
    assert res.status_code == 200, res.text
    err = res.json()["response"]["error"]
    assert err["code"] == "outcome_unknown"
    assert err["step"] == 1
    assert err["path"] == "vouchers/verify"
    assert err["rolled_back"] is False


def test_rate_limit_charges_n_hits_for_n_step_composite() -> None:
    fake = FakeBridge()
    client = _client(fake)
    client.app.state.co_limit = Limit(rpm=5, concurrency=5)
    three_steps = [_CREATE_SO, _VERIFY_SO, _VERIFY_SO]
    first = client.post(_URL, json=_req(three_steps))
    assert first.status_code == 200, first.text
    # 3 + 3 = 6 > 5，第二次被限流 429，且不转发到桥。
    second = client.post(_URL, json=_req(three_steps))
    assert second.status_code == 429, second.text
    assert second.json()["error"]["code"] == "rate_limited"
    assert "retry-after" in {k.lower() for k in second.headers}
    assert len(fake.calls) == 1


def test_rate_limit_count_over_rpm_is_non_retryable_400() -> None:
    fake = FakeBridge()
    client = _client(fake)
    client.app.state.co_limit = Limit(rpm=2, concurrency=5)
    res = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO, _VERIFY_SO]))
    assert res.status_code == 400, res.text
    err = res.json()["error"]
    assert err["code"] == "bad_request"
    assert err["retryable"] is False
    assert err["field"] == "steps"
    assert "retry-after" not in {k.lower() for k in res.headers}
    assert fake.calls == []


def test_rate_limit_refused_composite_does_not_burn_n_hits() -> None:
    fake = FakeBridge()
    client = _client(fake)
    client.app.state.co_limit = Limit(rpm=4, concurrency=5)
    bad_three = [_CREATE_SO, _VERIFY_SO, {"path": "no/such/route", "body": {}}]
    denied = client.post(_URL, json=_req(bad_three))
    assert denied.status_code == 400
    # 拒绝的 3 步请求只消耗 slot 的 1 次（不补扣 2 次），因此随后合法的 3 步请求（1 + 3 = 4 <= 4）可以通过。
    ok = client.post(_URL, json=_req([_CREATE_SO, _VERIFY_SO, _VERIFY_SO]))
    assert ok.status_code == 200, ok.text
    assert len(fake.calls) == 1


def test_rate_limit_wait_uses_needed_expiry_and_atomic_pair() -> None:
    now = [0.0]
    global_lim = Limit(rpm=10, concurrency=5, window=60.0, clock=lambda: now[0])
    caller_lim = Limit(rpm=5, concurrency=5, window=60.0, clock=lambda: now[0])
    # 在 t=0、t=10、t=20 各占 1 次，在 t=25 再由 slot 占 1 次（共 4 次）；此时 4 步请求需补扣 3 次 → 需 2 条过期（t=10 那条在 t=70 过期 → wait=45）。
    for ts in (0.0, 10.0, 20.0, 25.0):
        now[0] = ts
        assert global_lim.acquire("co")
        assert caller_lim.acquire("c1")
    with pytest.raises(Exception) as caught:
        charge_all([(global_lim, "co"), (caller_lim, "c1")], 4)
    err = caught.value
    assert err.status == 429
    assert err.retry_after == 45
    # caller_lim 拒绝时，global_lim 未被补扣额外次数（仍为 4 次）。
    assert len(global_lim._hits["co"]) == 4
    assert len(caller_lim._hits["c1"]) == 4
