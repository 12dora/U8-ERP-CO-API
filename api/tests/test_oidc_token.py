"""u8co-api oidc test-token 给出确切原因；HTTP 一侧仍是 401。按角色授权。"""

from __future__ import annotations

import io
import sys
import time

import pytest
from tests.oidc_support import ROW, run, write_trust  # noqa: F401
from tests.support import (
    AUD,
    ISS,
    JWK,
    KEY,
    KEY2,
    base_claims,
    entry,
    sign,
    static_jwks,
)
from u8co_api import cli, cli_common, jwks
from u8co_api.auth import TokenRefused, caller_from, verify_bearer
from u8co_api.errors import unavailable


@pytest.fixture(autouse=True)
def keys(monkeypatch):
    monkeypatch.setattr(jwks, "fetch_json", lambda _url: {"keys": [JWK]})


def _check(run, token: str, code: int = 0) -> dict:
    return run("test-token", stdin=token + "\n", code=code)


def test_an_accepted_token(run) -> None:
    write_trust(run.path, {**ROW, "accounts": ["801", "802"], "operators": {"deny": ["OP002"]}})
    exp = int(time.time()) + 600
    token = sign(base_claims(exp=exp, u8co_write=True, scope="openid", email="x@example.com"))
    found = _check(run, "Bearer " + token)
    result = found["result"]
    assert (result["entry"], result["read"], result["write"], result["mgmt"]) == ("app-a", True, True, False)
    assert result["accounts"] == ["801", "802"] and result["operators"] == {"allow": [], "deny": ["op002"]}
    assert result["valid_until"].endswith("Z")
    assert found["claims"]["names"] == ["aud", "azp", "email", "exp", "iss", "scope", "u8co_write"]
    assert found["claims"]["values"] == {"iss": ISS, "aud": AUD, "exp": exp, "scope": "openid"}
    assert "x@example.com" not in str(found) and "tool-a" not in str(found) and token not in str(found)


def test_accounts_follow_the_environment(run, monkeypatch) -> None:
    write_trust(run.path, {**ROW, "accounts": ["801", "802"]})
    monkeypatch.setenv("U8CO_ACCOUNTS", "802,803")
    found = _check(run, sign(base_claims(u8co_read=True)))
    assert found["result"]["accounts"] == ["802"] and "warning" not in found


@pytest.mark.parametrize(
    ("claims", "reason", "found"),
    (
        ({"iss": "https://other.example.com"}, "issuer", "https://other.example.com"),
        ({"aud": "someone-else"}, "audience", ["someone-else"]),
        ({"aud": None}, "claim_missing", "aud"),
        ({"iss": None}, "claim_missing", "iss"),
        ({"exp": None}, "claim_missing", "exp"),
        ({"exp": 1000}, "expired", None),
        ({"nbf": 9999999999}, "not_yet_valid", None),
    ),
)
def test_the_reason_is_exact_here_and_hidden_outside(run, claims, reason, found) -> None:
    write_trust(run.path, ROW)
    payload = {key: value for key, value in base_claims(**claims).items() if value is not None}
    token = sign(payload)
    error = _check(run, token, code=1)["error"]
    assert (error["code"], error.get("found")) == (reason, found)
    assert error["claims"]["names"] == sorted(payload) and token not in str(error)
    with pytest.raises(TokenRefused) as caught:
        verify_bearer(token, (entry(),), static_jwks(), 60)
    assert (caught.value.status, caught.value.code) == (401, "unauthorized")
    assert caught.value.refusal.reason == reason


def test_header_key_and_signature_reasons(run) -> None:
    write_trust(run.path, {**ROW, "algorithms": ["RS256", "PS256", "ES256"]})
    wrong = _check(run, sign(base_claims(), KEY2), code=1)["error"]
    assert (wrong["code"], wrong["entry"]) == ("signature", "app-a")
    assert _check(run, sign(base_claims(), KEY, "k9"), code=1)["error"]["code"] == "unknown_kid"
    assert _check(run, sign(base_claims(), KEY, "k1", "PS256"), code=1)["error"]["code"] == "key_type"
    refused = _check(run, sign(base_claims(), KEY, "k1", "RS512"), code=1)["error"]
    assert (refused["code"], refused["found"]) == ("algorithm", "RS512")
    assert _check(run, "opaque-token", code=1)["error"]["code"] == "not_jwt"
    assert _check(run, "u8co_0000000000000000_x", code=1)["error"]["code"] == "not_jwt"


def test_disabled_missing_and_unreachable(run, monkeypatch) -> None:
    write_trust(run.path)
    assert _check(run, sign(base_claims()), code=1)["error"]["code"] == "no_trust"
    write_trust(run.path, {**ROW, "disabled": True})
    disabled = _check(run, sign(base_claims()), code=1)["error"]
    assert (disabled["code"], disabled["entry"]) == ("disabled", "app-a")
    write_trust(run.path, ROW)

    def down(_url: str) -> dict:
        raise unavailable("无法获取签名密钥") from OSError(111, "Connection refused")

    monkeypatch.setattr(jwks, "fetch_json", down)
    error = _check(run, sign(base_claims()), code=1)["error"]
    assert error["code"] == "keys_unavailable" and "Connection refused" in error["message"]


def test_a_token_is_never_taken_from_an_argument(run) -> None:
    token = sign(base_claims())
    for args in (("test-token", token), ("test-token", f"--json={token}")):
        result = run(*args, code=2)
        assert result["error"]["code"] == "usage" and token not in str(result)
    assert run("test-token", code=2)["error"]["code"] == "usage"


def test_roles_are_shown_with_the_claim_names(run) -> None:
    write_trust(run.path, {**ROW, "write_role": "writer", "roles_claim": "realm_access.roles"})
    token = sign(base_claims(realm_access={"roles": ["writer", "other"]}, roles=["r"]))
    found = _check(run, token)
    assert found["result"]["write"] is True
    assert found["claims"]["values"]["realm_access.roles"] == ["other", "writer"]
    assert found["claims"]["values"]["roles"] == ["r"]


def _rights(claims: dict, **spec) -> tuple:
    caller = caller_from(base_claims(**claims), entry(**spec))
    return caller.read, caller.write, caller.mgmt


@pytest.mark.parametrize(
    "claims",
    (
        {"roles": ["w"]},
        {"roles": "w"},
        {"roles": {"w": {"100": "example.com"}}},
        {"roles": [{"w": {"100": "example.com"}}]},
    ),
)
def test_role_claim_shapes(claims) -> None:
    assert _rights(claims, write_role="w") == (False, True, False)


def test_roles_grant_only_what_is_configured() -> None:
    every = {"roles": ["r", "w", "m", ""]}
    assert _rights(every) == (False, False, False)
    assert _rights(every, read_role="r") == (True, False, False)
    assert _rights(every, mgmt_role="m") == (False, False, True)
    assert _rights({"roles": ["W", " w"]}, write_role="w") == (False, False, False)
    assert _rights({"roles": [{"name": "w"}, 3, None]}, write_role="w") == (False, False, False)
    nested = {"resource_access": {"u8co-api": {"roles": ["w"]}}}
    assert _rights(nested, write_role="w", roles_claim="resource_access.u8co-api.roles") == (False, True, False)
    url = {"https://example.com/roles": ["w"]}
    assert _rights(url, write_role="w", roles_claim="https://example.com/roles") == (False, True, False)
    assert _rights(nested, write_role="w", roles_claim="resource_access.absent.roles") == (False, False, False)



def test_control_characters_from_a_token_are_escaped_in_text_output(run, capsys, monkeypatch) -> None:
    shown = {"a\\u0007": ["\\u001b\\u202e", "中文", 1]}
    assert cli_common.printable({"a\x07": ["\x1b\u202e", "中文", 1]}) == shown
    write_trust(run.path, ROW)
    token = sign(base_claims(iss="https://idp.example.com/\x1b[2J\n令牌有效。"))
    monkeypatch.setattr(sys, "stdin", io.TextIOWrapper(io.BytesIO((token + "\n").encode())))
    assert cli.main(["oidc", "test-token", "--file", str(run.path)]) == 1
    error = capsys.readouterr().err
    assert "\x1b" not in error and "\\u001b[2J\\u000a令牌有效。" in error
