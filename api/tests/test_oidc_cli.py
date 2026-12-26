"""u8co-api oidc：信任项的增删改查、校验和写入规则。"""

from __future__ import annotations

import io
import json
import os
import stat
import sys

import pytest
from tests.key_support import key_row, write_keys_file
from tests.oidc_support import ROW, run, write_trust  # noqa: F401
from tests.support import AUD, ISS
from u8co_api import cli, file_store
from u8co_api.trust import load_trust

OTHER = {"name": "app-b", "issuer": "https://login.example.com/b", "audience": "u8co-b"}


def _error(result: dict) -> tuple:
    assert result["ok"] is False and set(result) == {"ok", "error"}
    error = result["error"]
    assert error["message"]
    return error["code"], error.get("field")


def _stored(path) -> list:
    return json.loads(path.read_text(encoding="utf-8"))


def test_add_creates_the_file_the_service_reads(run) -> None:
    made = run("add", stdin={**ROW, "write_scope": "u8co.write", "read_scope": ""})
    entry = made["entry"]
    assert (entry["name"], entry["source"], entry["disabled"]) == ("app-a", "file", False)
    assert (entry["write_claim"], entry["algorithms"], entry["roles_claim"]) == ("u8co_write", ["RS256"], "roles")
    assert (entry["accounts"], entry["operators"]) == (None, None)
    assert _stored(run.path) == [{**ROW, "write_scope": "u8co.write"}]
    assert load_trust({"U8CO_TRUST_FILE": str(run.path)})[0].write_scope == "u8co.write"
    if os.name == "posix":
        assert stat.S_IMODE(run.path.stat().st_mode) == 0o600
    listed = run("list")
    assert listed["file"] == str(run.path) and [item["name"] for item in listed["entries"]] == ["app-a"]


def test_the_shown_entry_is_valid_input(run) -> None:
    run("add", stdin={**ROW, "accounts": ["801"], "operators": {"allow": ["OP001"]}, "stats": True})
    shown = run("show", "app-a")["entry"]
    assert shown["operators"] == {"allow": ["OP001"], "deny": []}
    del shown["source"]
    assert run("update", "app-a", stdin=shown)["entry"] == run("show", "app-a")["entry"]


def test_update_merges_and_null_removes(run) -> None:
    run("add", stdin={**ROW, "accounts": ["801"], "write_scope": "u8co.write"})
    changed = run("update", "app-a", stdin={"audience": "u8co-2", "write_scope": None})["entry"]
    assert (changed["audience"], changed["write_scope"], changed["accounts"]) == ("u8co-2", "", ["801"])
    assert "write_scope" not in _stored(run.path)[0]
    assert run("update", "app-a", stdin={"accounts": None})["entry"]["accounts"] is None


@pytest.mark.parametrize("patch", ({"name": "app-c"}, {"caller": "app-c"}, {"name": "APP-A"}))
def test_update_refuses_another_name(run, patch) -> None:
    run("add", stdin=ROW)
    before = run.path.read_bytes()
    refused = run("update", "app-a", stdin={**patch, "audience": "u8co-2"}, code=1)
    assert _error(refused) == ("invalid", "name") and "add" in refused["error"]["message"]
    assert run.path.read_bytes() == before


def test_update_of_a_legacy_caller_key(run) -> None:
    row = {key: value for key, value in ROW.items() if key != "name"}
    write_trust(run.path, {**row, "caller": "legacy"})
    assert run("update", "legacy", stdin={"name": "legacy"})["entry"]["name"] == "legacy"
    assert "caller" not in _stored(run.path)[0]
    assert _error(run("update", "legacy", stdin={"caller": "app-b"}, code=1)) == ("invalid", "name")


def test_disable_enable_delete(run) -> None:
    run("add", stdin=ROW)
    run("add", stdin=OTHER)
    assert run("disable", "app-a")["entry"]["disabled"] is True
    assert _stored(run.path)[0]["disabled"] is True
    assert run("enable", "app-a")["entry"]["disabled"] is False
    assert run("delete", "app-a")["entry"]["name"] == "app-a"
    assert [row["name"] for row in _stored(run.path)] == ["app-b"]
    assert _error(run("show", "app-a", code=1)) == ("not_found", None)
    assert _error(run("delete", "app-a", code=1)) == ("not_found", None)


@pytest.mark.parametrize(
    ("change", "field"),
    (
        ({"name": "1x"}, "name"),
        ({"issuer": "http://idp.example.com"}, "issuer"),
        ({"issuer": None}, "issuer"),
        ({"audience": 3}, "audience"),
        ({"jwks_url": "http://idp.example.com/jwks"}, "jwks_url"),
        ({"jwks_url": "https://[x"}, "jwks_url"),
        ({"algorithms": ["HS256"]}, "algorithms"),
        ({"accounts": []}, "accounts"),
        ({"accounts": ""}, "accounts"),
        ({"operators": {"only": []}}, "operators"),
        ({"stats": "true"}, "stats"),
        ({"disabled": 1}, "disabled"),
        ({"read_claim": "u8co_write"}, "read_claim"),
        ({"write_role": "a", "read_role": "a"}, "read_role"),
        ({"write_role": "a", "mgmt_role": "a"}, "mgmt_role"),
        ({"roles_claim": "a b"}, "roles_claim"),
        ({"surprise": 1}, "surprise"),
        ({"surprise": None}, "surprise"),
    ),
)
def test_refused_entries_name_the_field_and_leave_the_file(run, change, field) -> None:
    run("add", stdin=OTHER)
    before = run.path.read_bytes()
    assert _error(run("add", stdin={**ROW, **change}, code=1)) == ("invalid", field)
    assert run.path.read_bytes() == before


@pytest.mark.parametrize(
    ("text", "code", "exit_code"),
    (("", "usage", 2), ("{", "invalid", 1), ("[]", "invalid", 1), ('{"name":"a","name":"b"}', "invalid", 1)),
)
def test_bad_standard_input(run, text, code, exit_code) -> None:
    assert _error(run("add", stdin=text, code=exit_code))[0] == code
    assert not run.path.exists()


def test_names_and_pairs_stay_unique(run, tmp_path, monkeypatch) -> None:
    run("add", stdin=ROW)
    assert _error(run("add", stdin={**OTHER, "name": "app-a"}, code=1)) == ("invalid", "name")
    assert _error(run("add", stdin={**ROW, "name": "app-c"}, code=1)) == ("invalid", "audience")
    keys = write_keys_file(tmp_path / "keys.json", key_row(name="app-k"))
    taken = {**OTHER, "name": "app-k"}
    assert _error(run("add", "--keys-file", keys, stdin=taken, code=1)) == ("invalid", "name")
    monkeypatch.setenv("U8CO_KEYS_FILE", keys)
    assert _error(run("add", stdin=taken, code=1)) == ("invalid", "name")
    assert [row["name"] for row in _stored(run.path)] == ["app-a"]


def test_environment_entries_are_listed_read_only(run, monkeypatch) -> None:
    monkeypatch.setenv("U8CO_OIDC_ISSUER", "https://login.example.com/env")
    monkeypatch.setenv("U8CO_OIDC_AUDIENCE", AUD)
    monkeypatch.setenv("U8CO_OIDC_WRITE_ROLE", "writer")
    assert _error(run("update", "default", stdin={"audience": "x"}, code=1)) == ("read_only", None)
    run("add", stdin=ROW)
    sources = {item["name"]: item["source"] for item in run("list")["entries"]}
    assert sources == {"app-a": "file", "default": "env"}
    assert run("show", "default")["entry"]["write_role"] == "writer"
    for command in ("delete", "disable", "enable"):
        assert _error(run(command, "default", code=1)) == ("read_only", None)
    assert _error(run("add", stdin={**OTHER, "name": "default"}, code=1)) == ("invalid", "name")


def test_a_bad_file_is_not_overwritten(run) -> None:
    run.path.write_text("{", encoding="utf-8")
    assert _error(run("add", stdin=ROW, code=1))[0] == "invalid"
    assert _error(run("list", code=1))[0] == "invalid"
    assert run.path.read_text(encoding="utf-8") == "{"


def test_a_duplicate_in_the_file_can_be_listed_and_removed(run) -> None:
    write_trust(run.path, ROW, {**OTHER, "name": "app-a"})
    assert "重复" in run("list")["warning"]
    run("delete", "app-a")
    assert [row["issuer"] for row in _stored(run.path)] == [OTHER["issuer"]]


@pytest.mark.skipif(os.name != "posix", reason="Windows 不看权限位")
def test_a_file_others_can_write_is_reported(run) -> None:
    write_trust(run.path, ROW)
    run.path.chmod(0o666)
    assert "可写" in run("list")["warning"]
    run("disable", "app-a")
    assert stat.S_IMODE(run.path.stat().st_mode) == 0o644


def test_a_held_lock_times_out(run, monkeypatch) -> None:
    run("add", stdin=ROW)
    monkeypatch.setattr(file_store, "LOCK_WAIT", 0.1)
    from u8co_api.trust_store import edit_rows

    with edit_rows(str(run.path), ()):
        assert _error(run("disable", "app-a", code=1))[0] == "locked"


def test_usage_errors_and_presets(run, capsys) -> None:
    assert _error(run("show", code=2))[0] == "usage"
    presets = run("presets")["presets"]
    assert [item["id"] for item in presets] == ["keycloak", "authentik", "entra", "casdoor", "zitadel"]
    assert all(len(item["hint"]) == 2 and item["rights"] in ("scope", "roles", "claim") for item in presets)


def test_text_output(run, monkeypatch, capsys) -> None:
    run("add", stdin={**ROW, "accounts": ["801"], "stats": True})
    capsys.readouterr()
    assert cli.main(["oidc", "show", "app-a"]) == 0
    shown = capsys.readouterr().out
    assert "名称：app-a" in shown and "账套上限：801" in shown and "调用统计" in shown
    assert cli.main(["oidc", "list"]) == 0 and ISS in capsys.readouterr().out
    assert cli.main(["oidc", "presets"]) == 0 and "Keycloak" in capsys.readouterr().out
    monkeypatch.setattr(sys, "stdin", io.TextIOWrapper(io.BytesIO(b"{}")))
    assert cli.main(["oidc", "add"]) == 1 and "错误：" in capsys.readouterr().err
