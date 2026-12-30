"""授权码客户端（pairing.py）与测试服务端（pair_peer.py）测试。"""

from __future__ import annotations

import json
import socket
import subprocess
import sys
import time
from pathlib import Path

import pytest
from pair_peer import PairServer, PeerConfig, encode_auth_code, encode_body, fixed_answer, secret_bytes
from setup_support import SECRET
from u8co_api import connect_file, pairing

VECTORS = json.loads((Path(__file__).parent / "connection_vectors.json").read_text(encoding="utf-8"))
PAIR_VECTOR = VECTORS["pair"]
CODE = PAIR_VECTOR["code"]
IPV4 = PAIR_VECTOR["auth"][0]["auth_code"]
NAME = PAIR_VECTOR["auth"][2]["auth_code"]


def test_shared_proof_vector():
    assert pairing.claim_proof(CODE) == PAIR_VECTOR["proof"]


@pytest.mark.parametrize("row", PAIR_VECTOR["auth"], ids=lambda row: row["host"])
def test_decoder_and_test_encoder_match_shared_vectors(row):
    assert pairing.decode_auth_code(row["auth_code"]) == (row["host"], row["port"], CODE)
    assert encode_auth_code(row["host"], row["port"], CODE) == row["auth_code"]


def test_ipv4_code_has_eight_groups():
    assert len(IPV4.replace("-", "")) == 32 and IPV4.count("-") == 7


@pytest.mark.parametrize(
    "variant",
    [
        IPV4.lower(),
        IPV4.replace("-", " "),
        IPV4.replace("-", ""),
        "  " + IPV4.replace("-", "\t") + "\n",
        IPV4.replace("0", "O"),
        IPV4.replace("0", "o"),
        PAIR_VECTOR["auth"][1]["auth_code"].replace("1", "I"),
        PAIR_VECTOR["auth"][1]["auth_code"].replace("1", "l"),
    ],
)
def test_input_is_normalised(variant):
    assert pairing.decode_auth_code(variant)[2] == CODE


def _swap_last(text: str, pick) -> str:
    last = text[-1]
    return text[:-1] + pairing.ALPHABET[pick(pairing.ALPHABET.index(last))]


@pytest.mark.parametrize(
    ("bad", "wanted"),
    [
        (IPV4[:-1] + "U", "授权码有误"),  # 字母表之外
        (IPV4 + "-0", "授权码有误"),  # 长度不对
        (IPV4[:-1], "授权码有误"),  # 长度不对
        ("", "授权码有误"),
        ("0000-0000", "授权码有误"),  # 过短
        (_swap_last(NAME, lambda v: v | 1), "授权码有误"),  # 末尾补位不为 0
        (_swap_last(IPV4, lambda v: v ^ 1), "授权码有误"),  # 校验不符
        (encode_body(bytes([4]) + (18089).to_bytes(2, "big") + bytes(4) + secret_bytes(CODE)), "无法识别"),
        (encode_body(bytes([1]) + (18089).to_bytes(2, "big") + bytes(5) + secret_bytes(CODE)), "无法识别"),
        (encode_auth_code("192.0.2.10", 0, CODE), "无法识别"),  # 端口 0
        (encode_body(bytes([3]) + (18089).to_bytes(2, "big") + b"a/b" + secret_bytes(CODE)), "无法识别"),
    ],
)
def test_decoder_rejects(bad, wanted):
    with pytest.raises(pairing.PairingError, match=wanted):
        pairing.decode_auth_code(bad)


def test_typing_error_is_caught_before_any_request(monkeypatch):
    monkeypatch.setattr(pairing, "_post_claim", lambda *a: pytest.fail("不应发出请求"))
    with pytest.raises(pairing.PairingError, match="授权码有误"):
        pairing.claim(_swap_last(IPV4, lambda v: v ^ 1))


def _peer(**extra) -> PairServer:
    fields = {"code": CODE, "bridge_url": "http://192.0.2.99:18089/u8co", "secret": SECRET, "accounts": ("801",)}
    server = PairServer(PeerConfig(**{**fields, **extra}))
    server.start()
    return server


def test_claim_uses_address_of_code_and_once_stops_server():
    server = _peer(once=True, accounts=("801", "802"), read_only=("802",))
    try:
        conn = pairing.claim(server.auth_code)
        assert conn.bridge_url == f"http://127.0.0.1:{server.port}/u8co"
        assert conn.secret == SECRET
        assert conn.accounts == ("801", "802")
        assert conn.read_only_accounts == ("802",)
        time.sleep(0.15)
        with pytest.raises(pairing.PairingError, match="无法连接 U8 应用服务器"):
            pairing.claim(server.auth_code)
    finally:
        server.close()


def test_wrong_secret_does_not_stop_server():
    server = _peer()
    try:
        other = encode_auth_code("127.0.0.1", server.port, "0000-0000-0000-0000")
        with pytest.raises(pairing.PairingError, match="已被新的授权码取代"):
            pairing.claim(other)
        assert pairing.claim(server.auth_code).secret == SECRET
    finally:
        server.close()


def test_wrong_address_names_source_address():
    server = _peer(client_address="192.0.2.20")
    try:
        with pytest.raises(pairing.PairingError, match="识别到的本机地址为 127.0.0.1，请按此地址重新生成授权码"):
            pairing.claim(server.auth_code)
    finally:
        server.close()


def test_clock_skew_is_reported():
    server = _peer(skew=600)
    try:
        with pytest.raises(pairing.PairingError, match="时间偏差"):
            pairing.claim(server.auth_code)
    finally:
        server.close()


def test_unreadable_and_unencrypted_answers_are_refused():
    server = _peer()
    try:
        server.raw_override = b"not json"
        with pytest.raises(pairing.PairingError, match="无法解析"):
            pairing.claim(server.auth_code)
        # 明文未加密文档必须拒绝
        plain = connect_file.Connection("http://192.0.2.10:18089/u8co", SECRET, ("801",))
        server.raw_override = connect_file.dumps(plain)
        with pytest.raises(pairing.PairingError, match="无法解析或校验失败"):
            pairing.claim(server.auth_code)
        server.raw_override = b"x" * (pairing.MAX_RESPONSE_BYTES + 1)
        with pytest.raises(pairing.PairingError, match="64 KiB"):
            pairing.claim(server.auth_code)
    finally:
        server.close()


def _claim_from(httpd) -> None:
    pairing.claim(encode_auth_code("127.0.0.1", httpd.server_address[1], CODE))


@pytest.mark.parametrize(
    ("status", "body", "wanted"),
    [
        (404, b"", "授权码已失效：请在 U8 应用服务器上生成新的授权码"),
        (403, b'{"error":{"code":"wrong_address"}}', "核对本机地址后重新生成授权码"),
        (403, b'{"error":{"code":"wrong_address","address":"not an ip"}}', "核对本机地址后重新生成授权码"),
        (403, b'{"error":{"code":"wrong_address","address":"192.0.2.30"}}', "本机地址为 192.0.2.30"),
        (400, b'{"error":{"code":"invalid"}}', "HTTP 400"),
        (502, b'{"error":{"code":[]}}', "HTTP 502"),
        (500, b"", "HTTP 500"),
    ],
)
def test_error_answers(status, body, wanted):
    httpd = fixed_answer(status, body)
    try:
        with pytest.raises(pairing.PairingError, match=wanted):
            _claim_from(httpd)
    finally:
        httpd.shutdown()
        httpd.server_close()


def test_pair_peer_cli_prints_auth_code(tmp_path):
    secret_file = tmp_path / "bridge.secret"
    secret_file.write_text(SECRET + "\n", encoding="ascii")
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    script = Path(__file__).parent / "pair_peer.py"
    args = ["--port", str(port), "--code", CODE, "--bridge-url", "http://192.0.2.10:18089/u8co"]
    args += ["--secret-file", str(secret_file), "--accounts", "801", "--advertise", f"127.0.0.1:{port}", "--once"]
    proc = subprocess.Popen([sys.executable, str(script), *args], stdout=subprocess.PIPE, text=True)
    try:
        shown = proc.stdout.readline().strip()
        assert pairing.decode_auth_code(shown) == ("127.0.0.1", port, CODE)
        conn = pairing.claim(shown)
        assert conn.accounts == ("801",) and conn.secret == SECRET
        assert proc.wait(timeout=5) == 0
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)
