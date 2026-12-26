"""调用方密钥文件的解析：字段规则、随机输入，以及出错时不回显填进去的内容。"""

from __future__ import annotations

import json
import random
import string
import sys
from datetime import datetime, timezone

import pytest
from tests.key_support import ID_A, ID_B, SECRET, key_row, token, write_keys_file
from u8co_api.caller_keys_file import (
    FILE_LIMIT,
    KeyEntry,
    KeyFileError,
    new_id,
    new_secret,
    parse_document,
    parse_entries,
    parse_key,
    read_key_file,
    refuse_shared_names,
    secret_digest,
    split_token,
    token_of,
)

NOW = datetime(2026, 6, 1, tzinfo=timezone.utc)


def _bytes(*rows: dict, **top) -> bytes:
    return json.dumps({"version": 1, "keys": list(rows), **top}).encode("utf-8")


def test_a_full_entry() -> None:
    row = key_row(
        write=True,
        stats=True,
        accounts="all",
        operators={"allow": [" OP001 "]},
        allowed_ips=["192.0.2.10", "2001:db8::/32"],
        expires_at="2027-01-01T08:00:00+08:00",
    )
    entry = parse_entries(parse_document(b"\xef\xbb\xbf" + _bytes(row)))[0]
    assert (entry.id, entry.name, entry.read, entry.write, entry.mgmt, entry.stats) == (
        ID_A, "app-a", True, True, False, True,
    )  # fmt: skip
    assert entry.accounts is None and entry.operators.permits("op001") and not entry.operators.permits("op002")
    assert entry.expires_at == datetime(2027, 1, 1, tzinfo=timezone.utc)
    assert entry.digest == secret_digest(SECRET) and entry.digest.hex() not in repr(entry)
    assert parse_entries({"version": 1, "keys": []}) == ()


def test_state_and_expiry_boundary() -> None:
    entry = parse_key(key_row(expires_at="2026-06-01T00:00:00Z"), "k")
    assert entry.state(NOW) == "expired"
    assert entry.state(datetime(2026, 5, 31, 23, 59, 59, tzinfo=timezone.utc)) == "active"
    assert parse_key(key_row(disabled=True, expires_at="2026-06-01T00:00:00Z"), "k").state(NOW) == "disabled"


@pytest.mark.parametrize(
    ("peer", "allowed"),
    (
        ("192.0.2.10", True),
        ("::ffff:192.0.2.10", True),
        ("192.0.2.11", False),
        ("198.51.100.77", True),
        ("198.51.101.1", False),
        ("2001:db8::5", True),
        ("2001:db9::5", False),
        ("testclient", False),
        ("", False),
        (None, False),
    ),
)
def test_peer_addresses(peer: str | None, allowed: bool) -> None:
    entry = parse_key(key_row(allowed_ips=["192.0.2.10", "198.51.100.0/24", "2001:db8::/32"]), "k")
    assert entry.allows_peer(peer) is allowed
    assert parse_key(key_row(), "k").allows_peer(peer) is True


BAD_ROWS = (
    {"id": "A" * 16},
    {"id": ID_A + "0"},
    {"id": 1},
    {"name": "1app"},
    {"name": "app a"},
    {"name": "app-a\n"},
    {"secret_sha256": "ab"},
    {"secret_sha256": "A" * 64},
    {"read": "true"},
    {"read": False},
    {"write": 1},
    {"stats": None},
    {"accounts": None},
    {"accounts": []},
    {"accounts": "ALL"},
    {"accounts": "801"},
    {"accounts": ["801", "801"]},
    {"accounts": ["all"]},
    {"operators": {"allowed": []}},
    {"operators": ["op001"]},
    {"allowed_ips": []},
    {"allowed_ips": "192.0.2.10"},
    {"allowed_ips": ["192.0.2.10/24"]},
    {"allowed_ips": [3221225994]},
    {"allowed_ips": ["host.example.com"]},
    {"allowed_ips": ["::ffff:192.0.2.10"]},
    {"expires_at": "2027-01-01"},
    {"expires_at": "2027-01-01T00:00:00"},
    {"expires_at": 1},
    {"expires_at": "0001-01-01T00:00:00+14:00"},
    {"created_at": "yesterday"},
    {"created_at": None},
    {"disabled": "no"},
    {"token": "x"},
)


@pytest.mark.parametrize("extra", BAD_ROWS, ids=lambda extra: json.dumps(extra)[:40])
def test_bad_rows_are_refused(extra: dict) -> None:
    with pytest.raises(KeyFileError):
        parse_document(_bytes(key_row(**extra)))


@pytest.mark.parametrize(
    "content",
    (
        b"",
        b"[]",
        b"{",
        b"\xff\xfe",
        b'{"version": 1}',
        b'{"version": true, "keys": []}',
        b'{"version": 2, "keys": []}',
        b'{"version": 1, "keys": {}}',
        b'{"version": 1, "keys": [], "keys": []}',
        b'{"version": 1, "keys": [1]}',
        b'{"version": 1, "keys": [], "x": 0}',
        b"[" * 200_000,
    ),
    ids=range(12),
)
def test_bad_documents_are_refused(content: bytes) -> None:
    with pytest.raises(KeyFileError):
        parse_document(content)


def test_ids_are_unique_and_names_are_not() -> None:
    assert len(parse_entries(parse_document(_bytes(key_row(), key_row(ID_B))))) == 2
    with pytest.raises(KeyFileError, match="重复的密钥编号"):
        parse_document(_bytes(key_row(), key_row(name="app-b")))


def test_a_name_used_by_oidc_trust_is_refused() -> None:
    entries = (parse_key(key_row(), "k"),)
    refuse_shared_names(entries, frozenset({"app-b"}))
    with pytest.raises(KeyFileError, match="app-a"):
        refuse_shared_names(entries, frozenset({"app-a"}))


def test_a_secret_pasted_into_the_wrong_field_is_not_echoed() -> None:
    for field in ("id", "name", "secret_sha256"):
        with pytest.raises(KeyFileError) as caught:
            parse_document(_bytes(key_row(**{field: token()})))
        assert SECRET not in str(caught.value)


def test_file_size_and_permissions(tmp_path) -> None:
    path = write_keys_file(tmp_path / "keys.json", key_row())
    assert parse_document(read_key_file(path))["keys"][0]["id"] == ID_A
    # Windows 上权限位造不出放宽的文件（见 test_private_file）。
    if sys.platform != "win32":
        (tmp_path / "keys.json").chmod(0o620)
        with pytest.raises(KeyFileError, match="可写"):
            read_key_file(path)
        (tmp_path / "keys.json").chmod(0o640)
        read_key_file(path)
    (tmp_path / "keys.json").write_bytes(b" " * (FILE_LIMIT + 1))
    with pytest.raises(KeyFileError, match="1 MiB"):
        read_key_file(path)
    with pytest.raises(KeyFileError) as caught:
        read_key_file(str(tmp_path / "absent.json"))
    assert caught.value.code == "file_error"


# ---- 随机输入（固定种子）----


def test_generated_tokens_round_trip() -> None:
    used: set[str] = set()
    for _ in range(300):
        key_id, secret = new_id(used), new_secret()
        used.add(key_id)
        assert split_token(token_of(key_id, secret)) == (key_id, secret)
    assert len(used) == 300


def test_new_id_never_returns_a_used_id(monkeypatch) -> None:
    drawn = iter([ID_A, ID_A, ID_B])
    monkeypatch.setattr("u8co_api.caller_keys_file.secrets.token_hex", lambda _size: next(drawn))
    assert new_id({ID_A}) == ID_B


def test_a_changed_token_never_splits_into_the_same_parts() -> None:
    rng = random.Random(189)
    good = token()
    alphabet = string.printable + "密é\x00\u2028"
    for _ in range(3000):
        at = rng.randrange(len(good) + 1)
        kind = rng.randrange(3)
        char = rng.choice(alphabet)
        changed = (good[:at] + good[at + 1 :], good[:at] + char + good[at:], good[:at] + char + good[at + 1 :])[kind]
        if changed != good:
            assert split_token(changed) != (ID_A, SECRET)
            if kind < 2:
                assert split_token(changed) is None


def _junk(rng: random.Random, depth: int = 0) -> object:
    simple = (None, True, False, 0, -1, 1.5, "", "all", "801", ID_A, "2027-01-01T00:00:00Z", "192.0.2.0/24", "\ud800")
    kind = rng.randrange(8 if depth < 2 else 6)
    if kind < 6:
        return rng.choice(simple)
    if kind == 6:
        return [_junk(rng, depth + 1) for _ in range(rng.randrange(3))]
    return {rng.choice(("allow", "deny", "x")): _junk(rng, depth + 1) for _ in range(rng.randrange(3))}


def test_random_field_values_give_an_entry_or_a_key_file_error() -> None:
    rng = random.Random(2026)
    fields = [*key_row(), "write", "mgmt", "stats", "operators", "allowed_ips", "expires_at", "disabled", "other"]
    accepted = 0
    for _ in range(4000):
        row = key_row()
        for field in rng.sample(fields, rng.randrange(1, 4)):
            row[field] = _junk(rng)
        try:
            entry = parse_key(row, "k")
        except KeyFileError:
            continue
        accepted += 1
        assert isinstance(entry, KeyEntry)
        # 权限只来自 JSON 布尔 true。
        for flag in ("read", "write", "mgmt", "stats", "account_ops"):
            assert getattr(entry, flag) is (row.get(flag) is True)
        assert (entry.accounts is None) == (row["accounts"] == "all")
        assert (entry.networks is None) == (row.get("allowed_ips") is None)
    assert accepted > 100
