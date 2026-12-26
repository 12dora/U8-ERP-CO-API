"""连接文件：与 Windows 写方共用的向量、口令保护、内容校验、文件权限。"""

from __future__ import annotations

import base64
import json
import os
import stat
from pathlib import Path

import pytest
from u8co_api import connect_file as cf

VECTORS = json.loads((Path(__file__).parent / "connection_vectors.json").read_text(encoding="utf-8"))["vectors"]
SEALED = [row for row in VECTORS if row["password"]]
SAMPLE = cf.Connection("http://192.0.2.10:18089/u8co", "ab" * 32, ("801", "802"), ("802",), "0.2.0")


def _expected(row: dict) -> cf.Connection:
    values = row["connection"]
    lists = {key: tuple(values[key]) for key in ("accounts", "read_only_accounts")}
    return cf.Connection(**{**values, **lists})


@pytest.mark.parametrize("row", VECTORS, ids=lambda row: row["name"])
def test_vector_reads(row):
    data = json.dumps(row["envelope"]).encode() if row["password"] else row["plaintext"].encode()
    assert cf.loads(data, row["password"]) == _expected(row)
    assert cf.loads(b"\xef\xbb\xbf" + data, row["password"]) == _expected(row)


@pytest.mark.parametrize("row", SEALED, ids=lambda row: row["name"])
def test_vector_seals_identically(row):
    salt, iv = base64.b64decode(row["salt"]), base64.b64decode(row["iv"])
    made = cf.seal(row["plaintext"].encode(), row["password"], salt, iv, row["iterations"])
    assert made == row["envelope"]


def test_password_protection_round_trip():
    data = cf.dumps(SAMPLE, "示例口令")
    assert SAMPLE.secret.encode() not in data and b"192.0.2.10" not in data
    with pytest.raises(cf.PasswordRequired):
        cf.loads(data)
    with pytest.raises(cf.ConnectFileError, match="口令不正确"):
        cf.loads(data, "别的口令")
    found = cf.loads(data, "示例口令")
    assert found.secret == SAMPLE.secret and found.read_only_accounts == ("802",) and found.created_at


@pytest.mark.parametrize("name", ["data", "tag", "iv", "salt"])
def test_changed_file_is_refused(name):
    document = json.loads(cf.dumps(SAMPLE, "pw"))
    holder = document if name in document else document["encryption"]
    raw = bytearray(base64.b64decode(holder[name]))
    raw[0] ^= 1
    holder[name] = base64.b64encode(bytes(raw)).decode()
    with pytest.raises(cf.ConnectFileError):
        cf.loads(json.dumps(document).encode(), "pw")


@pytest.mark.parametrize(
    "change",
    [
        {"format": "other"},
        {"version": 2},
        {"secret": "AB" * 32},
        {"bridge_url": "http://192.0.2.10:18089/"},
        {"accounts": ["8011"]},
        {"read_only_accounts": ["803"]},
    ],
)
def test_bad_content(change):
    document = {**json.loads(cf.dumps(SAMPLE)), **change}
    with pytest.raises(cf.ConnectFileError) as failure:
        cf.loads(json.dumps(document).encode())
    assert SAMPLE.secret not in str(failure.value)


@pytest.mark.parametrize("iterations", [1, 99_999, 10_000_001, "600000"])
def test_iteration_bounds(iterations):
    document = json.loads(cf.dumps(SAMPLE, "pw"))
    document["encryption"]["iterations"] = iterations
    with pytest.raises(cf.ConnectFileError, match="iterations"):
        cf.loads(json.dumps(document).encode(), "pw")


@pytest.mark.skipif(os.name == "nt", reason="POSIX 权限位")
def test_written_file_is_private(tmp_path):
    path = str(tmp_path / "site.u8co-connect")
    cf.write(path, SAMPLE)
    assert stat.S_IMODE(os.stat(path).st_mode) == 0o600
    assert cf.read(path).bridge_url == SAMPLE.bridge_url


def test_a_password_requires_a_protected_file():
    # 传递中被换成不带保护的文件时，给了口令就不能用。
    with pytest.raises(cf.ConnectFileError, match="没有口令保护"):
        cf.loads(cf.dumps(SAMPLE), "示例口令")


@pytest.mark.parametrize("name", ["salt", "iv"])
def test_a_header_without_salt_or_iv(name):
    document = json.loads(cf.dumps(SAMPLE, "示例口令"))
    del document["encryption"][name]
    with pytest.raises(cf.ConnectFileError, match="内容不完整"):
        cf.loads(json.dumps(document).encode(), "示例口令")
