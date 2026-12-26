"""u8co-api oidc discover 的结果和错误分类（经由 jwks.fetch_json 的同一套访问限制）。"""

from __future__ import annotations

import io
import json
import ssl
import urllib.error

import pytest
from tests.oidc_support import run  # noqa: F401
from tests.support import ISS, JWK, JWKS_URL
from u8co_api import jwks

DOCUMENT_URL = ISS + "/.well-known/openid-configuration"
DOCUMENT = {
    "issuer": ISS,
    "jwks_uri": JWKS_URL,
    "token_endpoint": ISS + "/oauth/token",
    "id_token_signing_alg_values_supported": ["RS256", "HS256"],
}


@pytest.fixture
def web(monkeypatch):
    """web(地址=字节 / 对象 / 异常) 设定各地址的回应。"""
    pages: dict = {DOCUMENT_URL: DOCUMENT, JWKS_URL: {"keys": [JWK]}}

    def open_url(request, timeout):
        assert timeout == 5
        found = pages[request.full_url]
        if isinstance(found, BaseException):
            raise found
        return io.BytesIO(found if isinstance(found, bytes) else json.dumps(found).encode())

    monkeypatch.setattr(jwks._OPENER, "open", open_url)
    return pages


def test_a_provider(run, web) -> None:
    found = run("discover", "--issuer", ISS)
    assert found == {
        "ok": True,
        "provider": {
            "issuer": ISS,
            "jwks_uri": JWKS_URL,
            "token_endpoint": ISS + "/oauth/token",
            "algorithms": ["RS256"],
            "key_count": 1,
        },
    }
    web[JWKS_URL] = {"keys": [{key: value for key, value in JWK.items() if key != "alg"}]}
    assert run("discover", "--issuer", ISS)["provider"]["algorithms"] == ["RS256"]


def test_a_trailing_slash_is_pointed_out(run, web) -> None:
    web[DOCUMENT_URL] = {**DOCUMENT, "issuer": ISS + "/"}
    found = run("discover", "--issuer", ISS)
    assert found["provider"]["issuer"] == ISS + "/" and "/" in found["warning"]


_CERT = ssl.SSLCertVerificationError(1, "certificate verify failed")


@pytest.mark.parametrize(
    ("answer", "code"),
    (
        (urllib.error.URLError(ConnectionRefusedError(111, "Connection refused")), "unreachable"),
        (urllib.error.URLError(TimeoutError()), "unreachable"),
        (TimeoutError(), "unreachable"),
        (urllib.error.URLError(ssl.SSLError("WRONG_VERSION_NUMBER")), "unreachable"),
        (urllib.error.URLError(_CERT), "tls_untrusted"),
        (urllib.error.HTTPError(DOCUMENT_URL, 404, "Not Found", None, None), "not_provider"),
        (b"<html>", "not_provider"),
        (b"[]", "not_provider"),
        pytest.param(b"x" * (256 * 1024 + 1), "not_provider", id="too-long"),
        ({"issuer": ISS}, "not_provider"),
        ({**DOCUMENT, "jwks_uri": "http://idp.example.com/jwks"}, "not_provider"),
        ({**DOCUMENT, "issuer": "https://other.example.com"}, "issuer_mismatch"),
    ),
)
def test_failures_have_their_own_codes(run, web, answer, code) -> None:
    web[DOCUMENT_URL] = answer
    error = run("discover", "--issuer", ISS, code=1)["error"]
    assert error["code"] == code and error["message"]
    if code == "issuer_mismatch":
        assert error["found"] == "https://other.example.com"


@pytest.mark.parametrize("answer", ({"keys": []}, {"keys": 1}, {"keys": [{"kty": "oct", "kid": "a", "k": "AA"}]}))
def test_keys_must_be_usable(run, web, answer) -> None:
    web[JWKS_URL] = answer
    assert run("discover", "--issuer", ISS, code=1)["error"]["code"] == "not_provider"


def test_the_issuer_must_be_https(run, web) -> None:
    for issuer in ("http://idp.example.com", "idp.example.com", "https://[x"):
        assert run("discover", "--issuer", issuer, code=1)["error"]["code"] == "invalid"
