"""配对协议客户端（pairing.py）与测试服务端（pair_peer.py）测试。"""

from __future__ import annotations

import json
import socket
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

import pytest
from pair_peer import PairServer, PeerConfig
from setup_support import SECRET
from u8co_api import connect_file, pairing

VECTORS = json.loads((Path(__file__).parent / "connection_vectors.json").read_text(encoding="utf-8"))
PAIR_VECTOR = VECTORS["pair"]


def test_shared_pair_vector():
    assert pairing.normalize_code(PAIR_VECTOR["code_shown"]) == PAIR_VECTOR["code"]
    assert pairing.claim_proof(PAIR_VECTOR["code_shown"]) == PAIR_VECTOR["proof"]
    assert pairing.claim_proof(PAIR_VECTOR["code"]) == PAIR_VECTOR["proof"]


@pytest.mark.parametrize(
    ("raw", "expected"),
    [
        ("7k3m-q9tx-2b4f-vwhj", "7K3MQ9TX2B4FVWHJ"),
        ("7K3M Q9TX 2B4F VWHJ", "7K3MQ9TX2B4FVWHJ"),
        ("oilO-IL01-2345-6789", "0110110123456789"),
    ],
)
def test_normalize_code_accepts_crockford_variants(raw, expected):
    assert pairing.normalize_code(raw) == expected


@pytest.mark.parametrize("bad", ["", "SHORT", "7K3M-Q9TX-2B4F-VWHU", "7K3M-Q9TX-2B4F-VWHJ-X"])
def test_normalize_code_rejects_invalid(bad):
    with pytest.raises(pairing.PairingError, match="配对码格式无效"):
        pairing.normalize_code(bad)


@pytest.mark.parametrize(
    ("raw", "expected"),
    [
        ("192.0.2.10", ("192.0.2.10", 18089)),
        ("192.0.2.10:19000", ("192.0.2.10", 19000)),
        ("[2001:db8::10]:18089", ("2001:db8::10", 18089)),
        ("2001:db8::10", ("2001:db8::10", 18089)),
        ("u8.example.com", ("u8.example.com", 18089)),
        ("u8.example.com:8080", ("u8.example.com", 8080)),
    ],
)
def test_parse_address_valid(raw, expected):
    assert pairing.parse_address(raw) == expected


@pytest.mark.parametrize("bad", ["", "http://192.0.2.10:18089", "192.0.2.10/u8co", "192.0.2.10:0", "192.0.2.10:99999"])
def test_parse_address_rejects_invalid(bad):
    with pytest.raises(pairing.PairingError, match="配对地址无效"):
        pairing.parse_address(bad)


def test_claim_uses_dialled_address_and_once_stops_server():
    cfg = PeerConfig(
        code=PAIR_VECTOR["code_shown"],
        bridge_url="http://192.0.2.99:18089/u8co",
        secret=SECRET,
        accounts=("801", "802"),
        read_only=("802",),
        once=True,
    )
    server = PairServer(cfg)
    server.start()
    try:
        conn = pairing.claim(server.address, PAIR_VECTOR["code_shown"])
        assert conn.bridge_url == f"http://127.0.0.1:{server.port}/u8co"
        assert conn.secret == SECRET
        assert conn.accounts == ("801", "802")
        assert conn.read_only_accounts == ("802",)
        time.sleep(0.15)
        with pytest.raises(pairing.PairingError, match="无法连接配对地址"):
            pairing.claim(server.address, PAIR_VECTOR["code_shown"])
    finally:
        server.close()


def test_wrong_code_does_not_stop_server():
    cfg = PeerConfig(code=PAIR_VECTOR["code"], bridge_url="http://192.0.2.10:18089/u8co", secret=SECRET, accounts=("801",))
    server = PairServer(cfg)
    server.start()
    try:
        with pytest.raises(pairing.PairingError, match="配对码不正确"):
            pairing.claim(server.address, "0000-0000-0000-0000")
        conn = pairing.claim(server.address, PAIR_VECTOR["code_shown"])
        assert conn.secret == SECRET
    finally:
        server.close()


def test_wrong_address_is_reported():
    cfg = PeerConfig(
        code=PAIR_VECTOR["code"],
        bridge_url="http://192.0.2.10:18089/u8co",
        secret=SECRET,
        accounts=("801",),
        client_address="192.0.2.20",
    )
    server = PairServer(cfg)
    server.start()
    try:
        with pytest.raises(pairing.PairingError, match="Linux 主机地址不一致"):
            pairing.claim(server.address, PAIR_VECTOR["code"])
    finally:
        server.close()


def test_clock_skew_is_reported():
    cfg = PeerConfig(
        code=PAIR_VECTOR["code"],
        bridge_url="http://192.0.2.10:18089/u8co",
        secret=SECRET,
        accounts=("801",),
        skew=600,
    )
    server = PairServer(cfg)
    server.start()
    try:
        with pytest.raises(pairing.PairingError, match="时间偏差"):
            pairing.claim(server.address, PAIR_VECTOR["code"])
    finally:
        server.close()


def test_unreadable_and_unencrypted_answers_are_refused():
    cfg = PeerConfig(code=PAIR_VECTOR["code"], bridge_url="http://192.0.2.10:18089/u8co", secret=SECRET, accounts=("801",))
    server = PairServer(cfg)
    server.start()
    try:
        server.raw_override = b"not json"
        with pytest.raises(pairing.PairingError, match="无法解析"):
            pairing.claim(server.address, PAIR_VECTOR["code"])
        # 明文未加密文档必须拒绝
        plain = connect_file.dumps(connect_file.Connection("http://192.0.2.10:18089/u8co", SECRET, ("801",)))
        server.raw_override = plain
        with pytest.raises(pairing.PairingError, match="无法解析或校验失败"):
            pairing.claim(server.address, PAIR_VECTOR["code"])
        server.raw_override = b"x" * (pairing.MAX_RESPONSE_BYTES + 1)
        with pytest.raises(pairing.PairingError, match="64 KiB"):
            pairing.claim(server.address, PAIR_VECTOR["code"])
    finally:
        server.close()


def test_404_means_pairing_not_open():
    class NotFound(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            self.send_response(404)
            self.send_header("Content-Length", "0")
            self.end_headers()

    httpd = HTTPServer(("127.0.0.1", 0), NotFound)
    port = httpd.server_address[1]
    thread = threading.Thread(target=httpd.serve_forever, args=(0.05,), daemon=True)
    thread.start()
    try:
        with pytest.raises(pairing.PairingError, match="配对未开启或已结束"):
            pairing.claim(f"127.0.0.1:{port}", PAIR_VECTOR["code"])
    finally:
        httpd.shutdown()
        httpd.server_close()


def test_pair_peer_cli_subprocess(tmp_path):
    secret_file = tmp_path / "bridge.secret"
    secret_file.write_text(SECRET + "\n", encoding="ascii")
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    script = Path(__file__).parent / "pair_peer.py"
    proc = subprocess.Popen(
        [
            sys.executable,
            str(script),
            "--port",
            str(port),
            "--code",
            PAIR_VECTOR["code_shown"],
            "--bridge-url",
            "http://192.0.2.10:18089/u8co",
            "--secret-file",
            str(secret_file),
            "--accounts",
            "801",
            "--once",
        ]
    )
    try:
        for _ in range(40):
            try:
                conn = pairing.claim(f"127.0.0.1:{port}", PAIR_VECTOR["code_shown"])
                break
            except pairing.PairingError:
                time.sleep(0.05)
        else:
            pytest.fail("pair_peer.py 未在预期时间内就绪")
        assert conn.accounts == ("801",) and conn.secret == SECRET
        assert proc.wait(timeout=5) == 0
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)
