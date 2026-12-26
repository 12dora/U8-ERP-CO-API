"""调用方密钥经真实应用的校验：权限、账套、统一的 401、审计、重读文件，以及与 OIDC 并用。假桥，不访问网络。"""

from __future__ import annotations

import json
import logging

import pytest
from tests.key_support import ID_A, ID_B, SECRET, SECRET_B, bearer, key_client, key_row, token, write_keys_file
from tests.support import audit_line, base_claims, entry, sign
from tests.test_co_gate import _HEX, _LOCAL, FakeBridge, _login
from u8co_api.auth import Caller, caller_key
from u8co_api.caller_keys import KeyRefused, KeyStore
from u8co_api.caller_keys_file import KeyFileError
from u8co_api.co_perm_ops import Ask, plan_of
from u8co_api.co_stats_capture import caller_of
from u8co_api.file_store import RELOAD_SECONDS
from u8co_api.readonly_exceptions import parse_exceptions

LOAD = "/v1/co/vouchers/load"
VERIFY = "/v1/co/sale-orders/verify"
MGMT = "/v1/co/mgmt/overview"
STATS = "/v1/co/stats/usage"
DOC = "/v1/openapi.json"
CHECK = "/v1/co/login-check"
PEER = "192.0.2.10"


@pytest.fixture
def make(tmp_path):
    def build(*rows: dict, bridge=None, **config):
        path = write_keys_file(tmp_path / "keys.json", *rows)
        ready = {"bridge_secret": _HEX, "bridge_url": _LOCAL, **config}
        return key_client(path, bridge=bridge or FakeBridge(), **ready)

    return build


def _post(client, path: str, value: str, acc: str = "801", **extra):
    return client.post(path, json=_login(acc=acc, **extra), headers=bearer(value))


def _last_audit(out: str) -> dict:
    return [json.loads(line) for line in out.splitlines() if line.startswith("{")][-1]


# ---- 权限 ----


def test_a_read_key_reads_and_cannot_do_more(make) -> None:
    bridge = FakeBridge()
    client = make(key_row(), bridge=bridge)
    assert _post(client, CHECK, token()).status_code == 200
    calls = len(bridge.calls)
    assert _post(client, VERIFY, token(), id=1, action="verify").status_code == 403
    assert client.get(STATS, headers=bearer(token())).status_code == 403
    reply = client.post(
        MGMT, json={"logins": [_login(acc="801")], "fiscal_year": 2026, "period_to": 1}, headers=bearer(token())
    )
    assert (reply.status_code, reply.json()["error"]["code"]) == (403, "mgmt_forbidden")
    assert len(bridge.calls) == calls


def test_a_write_key_and_the_caller_sent_to_the_bridge(make) -> None:
    bridge = FakeBridge()
    client = make(key_row(write=True), bridge=bridge)
    assert _post(client, VERIFY, token(), id=1, action="verify").status_code == 200
    sent = bridge.calls[-1][1]
    assert (sent["caller"], sent["caller_trust"]) == ("app-a", "app-a")
    assert SECRET not in json.dumps(bridge.calls)


def test_accounts_and_operators_limit_the_key(make) -> None:
    client = make(key_row(operators={"deny": ["op001"]}), key_row(ID_B, SECRET_B, accounts="all"))
    assert _post(client, CHECK, token()).json()["error"]["code"] == "operator_forbidden"
    other = _post(client, CHECK, token(), acc="802", operator="op002")
    assert other.json()["error"]["code"] == "account_not_allowed"
    for acc, status in (("801", 200), ("802", 200), ("803", 403)):
        assert _post(client, CHECK, token(ID_B, SECRET_B), acc=acc).status_code == status


# ---- 统一的 401 ----


@pytest.mark.parametrize(
    ("row", "value", "logged"),
    (
        ({}, token(ID_B), ("unknown_key", ID_B)),
        ({}, token(secret=SECRET_B), ("wrong_secret", ID_A)),
        ({"disabled": True}, token(), ("disabled", ID_A)),
        ({"expires_at": "2026-01-02T00:00:00Z"}, token(), ("expired", ID_A)),
        ({"allowed_ips": ["198.51.100.0/24"]}, token(), ("address", ID_A)),
        ({"disabled": True}, token(secret=SECRET_B), ("wrong_secret", ID_A)),
        ({}, "u8co_", ("malformed", None)),
        ({}, token() + "x", ("malformed", None)),
    ),
)
def test_every_refusal_looks_the_same(make, capsys, row, value, logged) -> None:
    reason, key_id = logged
    client = make(key_row(**row))
    capsys.readouterr()
    reply = _post(client, CHECK, value)
    out = capsys.readouterr()
    plain = client.post(CHECK, json=_login(acc="801"))
    assert (reply.status_code, reply.json()) == (401, plain.json())
    # 其余响应头也与没带令牌时相同。
    assert dict(reply.headers) == dict(plain.headers)
    line = audit_line(out.out, CHECK, 401)
    assert (line["auth_reason"], line["auth_key"], line["caller"], line["trust"]) == (reason, key_id, None, None)
    assert SECRET not in out.out + out.err and SECRET_B not in out.out + out.err


def test_a_forwarded_header_does_not_change_the_peer(make) -> None:
    client = make(key_row(allowed_ips=["198.51.100.7"]), key_row(ID_B, SECRET_B, allowed_ips=[PEER]))
    forged = {**bearer(token()), "X-Forwarded-For": "198.51.100.7"}
    assert client.post(CHECK, json=_login(acc="801"), headers=forged).status_code == 401
    assert _post(client, CHECK, token(ID_B, SECRET_B)).status_code == 200


@pytest.mark.parametrize(("keys_file", "expected"), [("keys.json", False), ("", None)])
def test_proxy_headers_are_off_only_with_a_key_file(monkeypatch, keys_file: str, expected: bool | None) -> None:
    # 没启用调用方密钥时不传这个参数，保持 uvicorn 缺省（本机代理的 X-Forwarded-* 照常生效）。
    from u8co_api import main

    seen: dict = {}
    monkeypatch.setattr("uvicorn.run", lambda *_args, **options: seen.update(options))
    monkeypatch.setenv("U8CO_KEYS_FILE", keys_file)
    main.main()
    assert seen.get("proxy_headers") is expected


# ---- 审计、统计、幂等、限流 ----


def test_audit_and_statistics_name_the_system_and_the_key(make, capsys) -> None:
    client = make(key_row())
    capsys.readouterr()
    _post(client, CHECK, token())
    line = _last_audit(capsys.readouterr().out)
    assert (line["trust"], line["caller"], line["sub"], line["user"]) == ("app-a", ID_A, None, None)
    assert "auth_reason" not in line

    class State:
        trust_name, caller_id, token_sub = "app-a", ID_A, None

    assert caller_of(State()) == f"app-a/{ID_A}"


def test_on_behalf_header_only_when_the_key_allows_it(make, capsys) -> None:
    user = "11111111-2222-4333-8444-555555555555"
    client = make(key_row(), key_row(ID_B, SECRET_B, on_behalf_header=True))
    for value, expected in ((token(), None), (token(ID_B, SECRET_B), user)):
        capsys.readouterr()
        client.post(CHECK, json=_login(acc="801"), headers={**bearer(value), "X-U8co-User": user})
        assert _last_audit(capsys.readouterr().out)["user"] == expected


def test_a_rotated_key_stays_the_same_caller(make) -> None:
    client = make(key_row(), key_row(ID_B, SECRET_B), rpm=1)
    assert _post(client, CHECK, token()).status_code == 200
    # 同名密钥共用频率名额和幂等记录。
    assert _post(client, CHECK, token(ID_B, SECRET_B)).status_code == 429
    assert caller_key(Caller(ID_A, "app-a", identity="app-a")) == caller_key(Caller(ID_B, "app-a", identity="app-a"))
    assert caller_key(Caller("tool", "app-a")) == "app-a:tool"


# ---- 两种方式 ----


def test_keys_and_oidc_work_together(make) -> None:
    client = make(key_row(), trust=(entry(name="app-b"),))
    assert _post(client, CHECK, token()).status_code == 200
    assert _post(client, CHECK, sign(base_claims(u8co_read=True))).status_code == 200
    assert _post(client, CHECK, sign(base_claims())).status_code == 403
    assert _post(client, CHECK, "not-a-token").status_code == 401


def test_a_key_without_a_key_file_is_refused(capsys) -> None:
    client = key_client("", trust=(entry(),))
    capsys.readouterr()
    assert client.get(DOC, headers=bearer(token())).status_code == 401
    assert audit_line(capsys.readouterr().out, DOC, 401)["auth_reason"] == "not_configured"
    assert client.get(DOC, headers=bearer(sign(base_claims(u8co_read=True)))).status_code == 200
    assert key_client("").get(DOC, headers=bearer(sign(base_claims(u8co_read=True)))).status_code == 401


def test_openapi_describes_both_ways_without_a_sample_key(make) -> None:
    reply = make(key_row()).get(DOC, headers=bearer(token()))
    scheme = reply.json()["components"]["securitySchemes"]["bearerAuth"]
    assert (scheme["type"], scheme["scheme"]) == ("http", "bearer")
    assert "调用方密钥" in scheme["description"] and "OIDC" in scheme["description"]
    assert ID_A not in reply.text and SECRET not in reply.text


# ---- 启动与重读 ----


def test_a_bad_file_stops_the_start(tmp_path) -> None:
    with pytest.raises(SystemExit, match="U8CO_KEYS_FILE"):
        key_client(str(tmp_path / "absent.json"))
    with pytest.raises(SystemExit, match="U8CO_KEYS_FILE"):
        key_client(write_keys_file(tmp_path / "bad.json", key_row(accounts=[])))
    with pytest.raises(SystemExit, match="app-a"):
        key_client(write_keys_file(tmp_path / "same.json", key_row()), trust=(entry(name="app-a"),))


class _Clock:
    now = 0.0

    def __call__(self) -> float:
        return self.now

    def tick(self) -> None:
        self.now += RELOAD_SECONDS


def _refused(store: KeyStore, value: str) -> str:
    with pytest.raises(KeyRefused) as caught:
        store.verify(value, PEER)
    return caught.value.reason


def test_changes_apply_without_a_restart(tmp_path) -> None:
    clock, path = _Clock(), tmp_path / "keys.json"
    store = KeyStore(write_keys_file(path, key_row()), clock=clock)
    assert store.verify(token(), PEER).client_id == ID_A
    write_keys_file(path, key_row(disabled=True), key_row(ID_B, SECRET_B))
    clock.tick()
    assert _refused(store, token()) == "disabled"
    assert store.verify(token(ID_B, SECRET_B), PEER).client_id == ID_B
    write_keys_file(path)
    clock.tick()
    assert _refused(store, token(ID_B, SECRET_B)) == "unknown_key"
    assert store.active() == ()


@pytest.mark.parametrize("damage", ("text", "gone", "shared_name"))
def test_a_bad_change_keeps_the_last_good_file(tmp_path, caplog, damage) -> None:
    clock, path = _Clock(), tmp_path / "keys.json"
    store = KeyStore(write_keys_file(path, key_row()), lambda: frozenset({"app-b"}), clock=clock)
    if damage == "text":
        path.write_text("{", encoding="utf-8")
    elif damage == "gone":
        path.unlink()
    else:
        write_keys_file(path, key_row(name="app-b"))
    with caplog.at_level(logging.WARNING, "u8co.api"):
        for _ in range(3):
            clock.tick()
            assert store.verify(token(), PEER).name == "app-a"
    assert store.health() == "degraded"
    assert len(caplog.records) == 1
    write_keys_file(path, key_row())
    clock.tick()
    assert store.health() == "ok"


def test_health_shows_only_the_state(make) -> None:
    client = make(key_row())
    assert client.get("/healthz").json()["caller_keys"] == "ok"
    assert client.get("/v1/co/health", headers=bearer(token())).json()["api_caller_keys"] == "ok"
    assert "caller_keys" not in key_client("").get("/healthz").json()


def test_a_bad_file_is_a_key_file_error(tmp_path) -> None:
    with pytest.raises(KeyFileError):
        KeyStore(str(tmp_path / "absent.json"))


# ---- 权限自检的范围 ----


def test_permission_check_uses_the_limits_of_every_key_with_the_name(tmp_path) -> None:
    rule = {"accounts": ["801", "802"], "callers": ["app-a"], "type": "vouchers", "op": "create", "voucher": "sale_order"}
    rules = parse_exceptions(json.dumps([rule]), ("801", "802"))
    rows = (
        key_row(operators={"allow": ["op001"]}),
        key_row(ID_B, SECRET_B, accounts=["802"], operators={"allow": ["op002"]}),
        key_row("00000000000000c3", accounts="all", disabled=True),
    )
    keys = KeyStore(write_keys_file(tmp_path / "keys.json", *rows)).active()
    plan = plan_of(Ask(("801", "802")), rules, keys)
    assert {acc: set(users) for acc, users in plan.checks.items()} == {"801": {"op001"}, "802": {"op002"}}
