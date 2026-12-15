"""CO bridge key derivation, password encryption, and request MAC. Test vectors only."""

from __future__ import annotations

import hashlib
import json
from pathlib import Path

import pytest
from u8co_api.co_crypto import (
    SignedRequest,
    auth_headers,
    body_bytes,
    canonical,
    derive_keys,
    encrypt_password,
    fresh_signed,
    sign,
)

SECRET = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff"
K_MAC = "a85c2c38ccf25d1c837ec12b0a3707ee6aa584ed7834f8eac3302f81098b6407"
K_ENC = "3d9103ebd3f1448ce0dab668a4ce27c51a2ff0ac0b10c90cc5c300520e3411bc"
IV = bytes.fromhex("0f0e0d0c0b0a09080706050403020100")
PASSWORD = "测试Pass#01"
PASSWORD_ENC = "Dw4NDAsKCQgHBgUEAwIBAK86wvyLgq4AmzNMoENmeZU="
BODY = (
    '{"acc":"998","year":"2026","operator":"op001","password_enc":"'
    + PASSWORD_ENC
    + '","date":"2026-09-26","id":9000000003,"action":"verify"}'
)
BODY_SHA = "98c5d2571d4765701ddcfc1ade19102114b4c8658a0d4b4e3596ece98084c106"
TS = "1790434800"
NONCE = "a1b2c3d4e5f60718293a4b5c6d7e8f90"
SIG = "dfc80957a80e21188add47a0bea3cfc917379139105a48337f91933a43b27a3a"
SALE_PATH = "/u8co/v1/sale-orders/verify"


def _vector_body() -> dict[str, object]:
    return {
        "acc": "998",
        "year": "2026",
        "operator": "op001",
        "password_enc": PASSWORD_ENC,
        "date": "2026-09-26",
        "id": 9000000003,
        "action": "verify",
    }


def test_derive_keys() -> None:
    k_mac, k_enc = derive_keys(SECRET)
    assert k_mac.hex() == K_MAC
    assert k_enc.hex() == K_ENC


def test_secret_must_be_lowercase_hex() -> None:
    with pytest.raises(ValueError) as caught:
        derive_keys(SECRET.upper())
    assert SECRET.upper() not in str(caught.value)


def test_encrypt_password() -> None:
    assert encrypt_password(bytes.fromhex(K_ENC), PASSWORD, IV) == PASSWORD_ENC


def test_random_iv_changes_ciphertext() -> None:
    k_enc = bytes.fromhex(K_ENC)
    assert encrypt_password(k_enc, PASSWORD) != encrypt_password(k_enc, PASSWORD)


def test_body_and_signature() -> None:
    raw = body_bytes(_vector_body())
    assert raw.decode("ascii") == BODY
    assert hashlib.sha256(raw).hexdigest() == BODY_SHA
    req = SignedRequest("POST", SALE_PATH, raw, TS, NONCE)
    assert sign(bytes.fromhex(K_MAC), req) == SIG


def test_auth_headers() -> None:
    raw = BODY.encode("ascii")
    req = SignedRequest("POST", SALE_PATH, raw, TS, NONCE)
    headers = auth_headers(bytes.fromhex(K_MAC), req)
    assert headers["X-U8co-Ts"] == TS
    assert headers["X-U8co-Nonce"] == NONCE
    assert headers["X-U8co-Sig"] == SIG


def test_auth_headers_fill_ts_and_nonce() -> None:
    k_mac = bytes.fromhex(K_MAC)
    req = fresh_signed("POST", SALE_PATH, b"{}")
    headers = auth_headers(k_mac, req)
    assert headers["X-U8co-Ts"] == req.ts
    assert headers["X-U8co-Ts"].isdigit()
    assert len(req.nonce) == 32
    assert headers["X-U8co-Sig"] == sign(k_mac, req)


def test_body_keeps_unicode() -> None:
    assert body_bytes({"name": "演示"}) == '{"name":"演示"}'.encode()


# 与 co/client 共用的协议向量：两边各读一遍，任何一边改了算法都会在这里对不上。
_VECTORS = json.loads(
    (Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/crypto_vectors.json").read_text(encoding="utf-8")
)


def test_shared_vectors_keys() -> None:
    for item in _VECTORS["keys"]:
        k_mac, k_enc = derive_keys(item["secret"])
        assert (k_mac.hex(), k_enc.hex()) == (item["k_mac"], item["k_enc"])


def test_shared_vectors_passwords() -> None:
    for item in _VECTORS["passwords"]:
        got = encrypt_password(bytes.fromhex(item["k_enc"]), item["password"], bytes.fromhex(item["iv"]))
        assert got == item["encrypted"]


def test_shared_vectors_requests() -> None:
    for item in _VECTORS["requests"]:
        req = SignedRequest(item["method"], item["path"], item["body"].encode(), item["ts"], item["nonce"])
        assert canonical(req).decode("ascii") == item["canonical"]
        assert sign(bytes.fromhex(item["k_mac"]), req) == item["signature"]
        assert auth_headers(bytes.fromhex(item["k_mac"]), req) == item["headers"]


def test_shared_vectors_rejected_inputs() -> None:
    for secret in _VECTORS["bad_secrets"]:
        with pytest.raises(ValueError):
            derive_keys(secret)
    for k_enc in _VECTORS["bad_k_enc"]:
        with pytest.raises(ValueError):
            encrypt_password(bytes.fromhex(k_enc), "x", bytes(16))
    good_k = bytes.fromhex(_VECTORS["keys"][0]["k_enc"])
    for iv in _VECTORS["bad_iv"]:
        with pytest.raises(ValueError):
            encrypt_password(good_k, "x", bytes.fromhex(iv))
    for item in _VECTORS["bad_requests"]:
        req = SignedRequest(item["method"], item["path"], item["body"].encode(), item["ts"], item["nonce"])
        with pytest.raises(ValueError):
            canonical(req)
        with pytest.raises(ValueError):
            sign(bytes.fromhex(item["k_mac"]), req)
