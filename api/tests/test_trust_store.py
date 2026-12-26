"""运行中重读信任配置：生效不必重启，坏内容沿用上一份，/healthz 报状态。"""

from __future__ import annotations

import contextlib
import json
import logging
import threading

import pytest
from fastapi.testclient import TestClient
from tests.key_support import bearer, key_row, token, write_keys_file
from tests.oidc_support import ROW, write_trust
from tests.support import JWK, KEY2, base_claims, entry, public_jwk, settings, sign, static_jwks
from u8co_api import caller_keys, caller_keys_file, trust_store
from u8co_api.caller_keys import KeyStore
from u8co_api.file_store import RELOAD_SECONDS
from u8co_api.jwks import JwksRegistry
from u8co_api.main import AppDeps, create_app
from u8co_api.trust import load_trust
from u8co_api.trust_store import TrustStore

DOC = "/v1/openapi.json"


class _Clock:
    def __init__(self) -> None:
        self.now = 100.0

    def __call__(self) -> float:
        return self.now

    def tick(self) -> None:
        self.now += RELOAD_SECONDS


def _store(path: str, env: dict | None = None):
    clock = _Clock()
    initial = load_trust({"U8CO_TRUST_FILE": path, **(env or {})})
    return TrustStore(path, initial, clock=clock), clock


def _client(path: str, **config) -> TestClient:
    env = {"U8CO_TRUST_FILE": path}
    ready = settings(trust=load_trust(env), trust_file=path, **config)
    return TestClient(create_app(AppDeps(settings=ready, jwks=static_jwks(), co_bridge=None)))


def _names(store: TrustStore) -> list[str]:
    return [item.name for item in store.entries()]


def test_changes_apply_without_a_restart(tmp_path) -> None:
    path = tmp_path / "trust.json"
    store, clock = _store(write_trust(path, ROW))
    write_trust(path, {**ROW, "disabled": True}, {**ROW, "name": "app-b", "audience": "other"})
    assert _names(store) == ["app-a"]
    clock.tick()
    assert _names(store) == ["app-b"] and store.names() == {"app-a", "app-b"} and store.health() == "ok"
    write_trust(path)
    clock.tick()
    assert _names(store) == []


@pytest.mark.parametrize("damage", ("text", "entry", "duplicate", "gone", "shared_name"))
def test_a_bad_change_keeps_the_last_good_file(tmp_path, caplog, damage) -> None:
    path = tmp_path / "trust.json"
    store, clock = _store(write_trust(path, ROW))
    keys = write_keys_file(tmp_path / "keys.json", key_row(name="app-k"))
    store.use_keys(KeyStore(keys, store.names).entries)
    if damage == "text":
        path.write_text("[", encoding="utf-8")
    elif damage == "gone":
        path.unlink()
    else:
        bad = {"entry": [{**ROW, "issuer": "x"}], "duplicate": [ROW, ROW], "shared_name": [{**ROW, "name": "app-k"}]}
        write_trust(path, *bad[damage])
    with caplog.at_level(logging.WARNING, "u8co.api"):
        for _ in range(3):
            clock.tick()
            assert _names(store) == ["app-a"]
    assert store.health() == "degraded"
    assert len([item for item in caplog.records if "U8CO_TRUST_FILE" in item.getMessage()]) == 1
    write_trust(path, ROW, {**ROW, "name": "app-b", "audience": "other"})
    clock.tick()
    assert _names(store) == ["app-a", "app-b"] and store.health() == "ok"


_MEETS: dict[str, threading.Barrier] = {}


def _pause_after(monkeypatch, module, name: str) -> None:
    """替换 module.name：调用后等另一个线程也到这里，等不到就继续。"""
    meet = _MEETS["check" if name == "refuse_shared_names" else "read"]
    real = getattr(module, name)

    def paused(*args, **kwargs):
        found = real(*args, **kwargs)
        with contextlib.suppress(threading.BrokenBarrierError):
            meet.wait(0.5)
        return found

    monkeypatch.setattr(module, name, paused)


def test_two_reloads_cannot_publish_the_same_name(tmp_path, monkeypatch) -> None:
    path = tmp_path / "trust.json"
    store, clock = _store(write_trust(path, ROW))
    keys_path = tmp_path / "keys.json"
    keys = KeyStore(write_keys_file(keys_path, key_row(name="app-k")), store.names, clock=clock)
    store.use_keys(keys.entries)
    write_trust(path, ROW, {**ROW, "name": "app-x", "audience": "other"})
    write_keys_file(keys_path, key_row(name="app-x"))
    monkeypatch.setitem(_MEETS, "read", threading.Barrier(2))
    monkeypatch.setitem(_MEETS, "check", threading.Barrier(2))
    # 两边都在读文件之后（各自正在重读，对方读不到新内容）和核对之后（还没换用）停一下。
    _pause_after(monkeypatch, trust_store, "read_trust_file")
    _pause_after(monkeypatch, caller_keys, "read_key_file")
    _pause_after(monkeypatch, caller_keys_file, "refuse_shared_names")
    clock.tick()
    threads = [threading.Thread(target=store.names), threading.Thread(target=keys.entries)]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join(10)
    assert not store.names() & {entry.name for entry in keys.entries()}
    assert "degraded" in (store.health(), keys.health())


def test_health_reports_a_bad_file_that_appears_after_the_start(tmp_path) -> None:
    path = tmp_path / "trust.json"
    clock = _Clock()
    store = TrustStore(str(path), (), clock=clock)
    path.write_text("{", encoding="utf-8")
    clock.tick()
    assert store.health() == "degraded"
    path.unlink()
    clock.tick()
    assert store.health() is None


@pytest.mark.parametrize("change", ({"disabled": True}, None, {"audience": "other"}))
def test_a_changed_entry_loses_its_cached_keys(tmp_path, monkeypatch, change) -> None:
    from u8co_api import file_store

    monkeypatch.setattr(file_store, "RELOAD_SECONDS", 0.0)
    published = {"keys": [JWK]}
    path = tmp_path / "trust.json"
    env = {"U8CO_TRUST_FILE": write_trust(path, ROW)}
    ready = settings(trust=load_trust(env), trust_file=str(path))
    registry = JwksRegistry((), fetch=lambda _url: published)
    client = TestClient(create_app(AppDeps(settings=ready, jwks=registry, co_bridge=None)))
    old = bearer(sign(base_claims(u8co_read=True)))
    assert client.get(DOC, headers=old).status_code == 200
    write_trust(path, *([] if change is None else [{**ROW, **change}]))
    assert client.get(DOC, headers=old).status_code == 401
    # 提供方换了密钥但沿用 kid：重新启用后按新公钥验证。
    published["keys"] = [public_jwk(KEY2, "k1")]
    write_trust(path, ROW)
    assert client.get(DOC, headers=old).status_code == 401
    assert client.get(DOC, headers=bearer(sign(base_claims(u8co_read=True), key=KEY2))).status_code == 200


def test_environment_entries_stay_and_a_file_may_appear_later(tmp_path) -> None:
    path = tmp_path / "trust.json"
    env = {"U8CO_OIDC_ISSUER": "https://login.example.com/env", "U8CO_OIDC_AUDIENCE": "a"}
    from u8co_api.trust import env_entries

    clock = _Clock()
    store = TrustStore(str(path), env_entries(env), clock=clock)
    assert _names(store) == ["default"] and store.health() == "ok"
    write_trust(path, ROW)
    clock.tick()
    assert _names(store) == ["app-a", "default"]


def test_health_is_absent_without_oidc(tmp_path) -> None:
    assert TrustStore(str(tmp_path / "absent.json"), ()).health() is None
    assert TrustStore("", (entry(),)).health() is None
    client = TestClient(create_app(AppDeps(settings=settings(), jwks=static_jwks())))
    assert "oidc_trust" not in client.get("/healthz").json()


def test_the_service_follows_the_file(tmp_path, monkeypatch) -> None:
    from u8co_api import file_store

    monkeypatch.setattr(file_store, "RELOAD_SECONDS", 0.0)
    path = tmp_path / "trust.json"
    client = _client(write_trust(path, ROW))
    headers = bearer(sign(base_claims(u8co_read=True)))
    assert client.get("/healthz").json()["oidc_trust"] == "ok"
    assert client.get(DOC, headers=headers).status_code == 200
    write_trust(path, {**ROW, "disabled": True})
    refused = client.get(DOC, headers=headers)
    write_trust(path, {**ROW, "audience": "other"})
    other = client.get(DOC, headers=headers)
    assert refused.status_code == other.status_code == 401
    assert set(refused.json()["error"]) == set(other.json()["error"]) == {"code", "message", "retryable"}
    path.write_text("{", encoding="utf-8")
    assert client.get("/healthz").json()["oidc_trust"] == "degraded"


def test_a_name_shared_with_a_key_stops_the_start(tmp_path) -> None:
    keys = write_keys_file(tmp_path / "keys.json", key_row())
    with pytest.raises(SystemExit, match="重复"):
        _client(write_trust(tmp_path / "trust.json", ROW), keys_file=keys)


def test_keys_and_trust_reload_against_each_other(tmp_path, monkeypatch) -> None:
    from u8co_api import file_store

    monkeypatch.setattr(file_store, "RELOAD_SECONDS", 0.0)
    path = tmp_path / "trust.json"
    keys = tmp_path / "keys.json"
    client = _client(write_trust(path, ROW), keys_file=write_keys_file(keys, key_row(name="app-k")))
    write_keys_file(keys, key_row(name="app-a"))
    assert client.get(DOC, headers=bearer(token())).status_code == 200
    assert client.get("/healthz").json()["caller_keys"] == "degraded"
    write_trust(path, {**ROW, "name": "app-b"})
    body = client.get("/healthz").json()
    assert (body["caller_keys"], body["oidc_trust"]) == ("ok", "ok")


def test_a_broken_start_is_refused(tmp_path) -> None:
    path = tmp_path / "trust.json"
    path.write_text(json.dumps([{"name": "x"}]), encoding="utf-8")
    with pytest.raises(SystemExit):
        TrustStore(str(path), ())
