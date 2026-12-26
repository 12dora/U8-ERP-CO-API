"""HTTP 推送：对本机真实的 http.server 收发，含 TLS、出箱循环和命令行。离线。"""

from __future__ import annotations

import base64
import hashlib
import hmac
import ipaddress
import json
import os
import socket
import ssl
import subprocess
import sys
import threading
import time
from datetime import UTC, datetime, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import pytest
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID
from u8co_events import main
from u8co_events.config import ConfigError
from u8co_events.diff import Scope
from u8co_events.http_push import load_key, sign
from u8co_events.outbox import OutboxLoop
from u8co_events.publisher import PublishError, build_publisher
from u8co_events.state import Store

from fakes_pub import BASE_CONF, make_config, make_event, make_row

EVENTS_DIR = Path(__file__).resolve().parents[1]
KEY = bytes(range(32))
SECRET = "whsec_" + base64.b64encode(KEY).decode()
QUERY = "token=query-token"


class _Server(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self) -> None:
        super().__init__(("127.0.0.1", 0), _Handler)
        self.requests: list[dict] = []
        self.statuses: list[int] = []
        self.hang = threading.Event()
        self.hanging = False
        self.close_after_reply = False
        self.reply = b"response-body-text"
        self.stall_body = False
        self.stall_chunk = False
        self.closed_one = threading.Event()

    def shutdown_request(self, request) -> None:
        super().shutdown_request(request)
        self.closed_one.set()

    def handle_error(self, request, client_address) -> None:
        return None


class _Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    timeout = 5
    server: _Server

    def do_POST(self) -> None:
        body = self.rfile.read(int(self.headers["Content-Length"]))
        self.server.requests.append(
            {"path": self.path, "headers": dict(self.headers), "body": body, "port": self.client_address[1]}
        )
        if self.server.hanging:
            self.server.hang.wait(10)
            self.close_connection = True
            return
        status = self.server.statuses.pop(0) if self.server.statuses else 200
        if status == 103:  # 只发中间应答，连接留着。
            self.wfile.write(b"HTTP/1.1 103 Early Hints\r\n\r\n")
            return
        if self.server.stall_chunk:  # 分块长度那一行只给一半。
            self.server.stall_chunk = False
            self.wfile.write(b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n1")
            self.server.hang.wait(10)
            self.close_connection = True
            return
        if self.server.stall_body:  # 头之后只给一个字节，其余一直不给。
            self.server.stall_body = False
            self.send_response(status)
            self.send_header("Content-Length", "100")
            self.end_headers()
            self.wfile.write(b"x")
            self.server.hang.wait(10)
            self.close_connection = True
            return
        reply = b"" if status == 204 else self.server.reply
        self.send_response(status)
        if 300 <= status < 400:
            self.send_header("Location", "/elsewhere")
        self.send_header("Content-Length", str(len(reply)))
        self.end_headers()
        self.wfile.write(reply)
        # 不发 Connection: close 就断开：客户端要在下一次发送前自己发现。
        self.close_connection = self.server.close_after_reply

    def log_message(self, *args: object) -> None:
        return None


def _serve(tls: ssl.SSLContext | None = None):
    server = _Server()
    if tls is not None:
        server.socket = tls.wrap_socket(server.socket, server_side=True)
    thread = threading.Thread(target=server.serve_forever, kwargs={"poll_interval": 0.05}, daemon=True)
    thread.start()
    return server


def _stop(server: _Server) -> None:
    server.hang.set()
    server.shutdown()
    server.server_close()


@pytest.fixture
def receiver():
    server = _serve()
    yield server
    _stop(server)


def _private(path: Path, text: str) -> str:
    path.write_text(text, encoding="utf-8")
    os.chmod(path, 0o600)
    return str(path)


def _url(server: _Server, scheme: str = "http") -> str:
    return f"{scheme}://127.0.0.1:{server.server_address[1]}/hooks/u8?{QUERY}"


def _cfg(tmp_path: Path, url: str, **push):
    conf = {"url": url, "secret_file": _private(tmp_path / "push.secret", SECRET + "\n")}
    conf.update(push)
    return make_config(str(tmp_path / "s.sqlite3"), publisher={"kind": "http"}, push=conf)


def _verify(request: dict) -> bool:
    """接收方的参考算法，不用被测代码。"""
    headers = request["headers"]
    content = f"{headers['webhook-id']}.{headers['webhook-timestamp']}.".encode() + request["body"]
    expected = "v1," + base64.b64encode(hmac.new(KEY, content, hashlib.sha256).digest()).decode()
    return hmac.compare_digest(headers["webhook-signature"], expected)


def test_signature_matches_specification_vector():
    key = base64.b64decode("MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw")
    got = sign(key, "msg_p5jXN8AQM9LWM0D4loKWxJek", "1614265330", b'{"test": 2432232314}')
    assert got == "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE="


@pytest.mark.parametrize(
    "secret",
    [
        "",
        base64.b64encode(KEY).decode(),
        "whsec_not base64!",
        "whsec_" + base64.b64encode(bytes(23)).decode(),
        "whsec_" + base64.b64encode(bytes(65)).decode(),
    ],
)
def test_bad_secret_is_a_config_error_without_the_content(tmp_path, secret):
    with pytest.raises(ConfigError, match="whsec_") as caught:
        load_key(_private(tmp_path / "k", secret))
    assert not secret or secret not in str(caught.value)


def test_posts_in_order_on_one_connection_with_valid_signature(tmp_path, receiver):
    pub = build_publisher(_cfg(tmp_path, _url(receiver)))
    rows = [make_row(seq, seq) for seq in (1, 2, 3)]
    for row in rows:
        pub.publish([row])
    pub.close()
    got = receiver.requests
    assert [r["body"].decode() for r in got] == [row.payload for row in rows]
    assert [r["headers"]["webhook-id"] for r in got] == [row.event_id for row in rows]
    assert len({r["port"] for r in got}) == 1
    assert all(_verify(r) for r in got)
    first = got[0]
    assert first["path"] == f"/hooks/u8?{QUERY}"
    assert first["headers"]["Content-Type"] == "application/json; charset=utf-8"
    assert first["headers"]["User-Agent"].startswith("u8co-events/")
    assert abs(time.time() - int(first["headers"]["webhook-timestamp"])) < 60


def test_reconnects_after_the_receiver_closed_the_idle_connection(tmp_path, receiver):
    receiver.close_after_reply = True
    pub = build_publisher(_cfg(tmp_path, _url(receiver)))
    pub.publish([make_row(1, 1)])
    assert receiver.closed_one.wait(5)
    pub.publish([make_row(2, 2)])
    pub.close()
    assert len(receiver.requests) == 2
    assert receiver.requests[0]["port"] != receiver.requests[1]["port"]


@pytest.mark.parametrize("status", [199, 301, 302, 307, 400, 401, 500, 503])
def test_anything_but_2xx_fails_and_redirects_are_not_followed(tmp_path, receiver, status):
    receiver.statuses = [status]
    pub = build_publisher(_cfg(tmp_path, _url(receiver)))
    with pytest.raises(PublishError) as caught:
        pub.publish([make_row(1)])
    pub.close()
    text = str(caught.value)
    assert str(status) in text
    assert "query-token" not in text and SECRET not in text and "response-body-text" not in text
    assert len(receiver.requests) == 1


@pytest.mark.parametrize("status", [200, 201, 202, 204, 299])
def test_any_2xx_is_delivered(tmp_path, receiver, status):
    receiver.statuses = [status]
    pub = build_publisher(_cfg(tmp_path, _url(receiver)))
    pub.publish([make_row(1)])
    pub.close()


@pytest.mark.parametrize("status", [103, 302, 500])
def test_connection_is_not_reused_after_a_failed_reply(tmp_path, receiver, status):
    receiver.statuses = [status]
    pub = build_publisher(_cfg(tmp_path, _url(receiver)))
    with pytest.raises(PublishError, match=str(status)):
        pub.publish([make_row(1)])
    pub.publish([make_row(1)])
    pub.close()
    first, second = receiver.requests
    assert first["port"] != second["port"]


@pytest.mark.parametrize("status", [200, 204])
def test_empty_reply_keeps_the_connection(tmp_path, receiver, status):
    receiver.reply = b""
    receiver.statuses = [status, status]
    pub = build_publisher(_cfg(tmp_path, _url(receiver)))
    for seq in (1, 2):
        pub.publish([make_row(seq, seq)])
    pub.close()
    assert len({r["port"] for r in receiver.requests}) == 1


@pytest.mark.parametrize("stall", ["stall_body", "stall_chunk"])
def test_unfinished_body_does_not_hold_the_delivery(tmp_path, receiver, stall):
    setattr(receiver, stall, True)
    pub = build_publisher(_cfg(tmp_path, _url(receiver), timeout_seconds=30))
    started = time.monotonic()
    pub.publish([make_row(1, 1)])
    assert time.monotonic() - started < 5
    pub.publish([make_row(2, 2)])
    pub.close()
    first, second = receiver.requests
    assert first["port"] != second["port"]


class _JoinRecorder:
    def __init__(self) -> None:
        self.waited: float | None = None

    def is_alive(self) -> bool:
        return True

    def join(self, timeout: float) -> None:
        self.waited = timeout


@pytest.mark.parametrize(("bridge_timeout", "push_timeout", "waited"), [(5, 60, 70), (60, 10, 70)])
def test_shutdown_waits_for_the_longer_time_limit(tmp_path, bridge_timeout, push_timeout, waited):
    conf = {
        "url": "http://example.com/hooks",
        "secret_file": _private(tmp_path / "push.secret", SECRET),
        "timeout_seconds": push_timeout,
    }
    bridge = dict(BASE_CONF["bridge"], timeout_seconds=bridge_timeout)
    cfg = make_config(str(tmp_path / "s.sqlite3"), bridge=bridge, publisher={"kind": "http"}, push=conf)
    runner = main.Runner(cfg, None, build_publisher(cfg))
    runner.threads["outbox"] = thread = _JoinRecorder()
    runner.stop.set()
    assert runner.wait() == main.EXIT_OK
    assert thread.waited == pytest.approx(waited, abs=1)


def test_timeout_fails(tmp_path, receiver):
    receiver.hanging = True
    pub = build_publisher(_cfg(tmp_path, _url(receiver), timeout_seconds=1))
    with pytest.raises(PublishError, match="TimeoutError"):
        pub.publish([make_row(1)])
    receiver.hang.set()
    receiver.hanging = False
    pub.publish([make_row(1)])
    pub.close()


def test_connection_refused_fails_without_the_url(tmp_path):
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    pub = build_publisher(_cfg(tmp_path, f"http://127.0.0.1:{port}/hooks?{QUERY}"))
    with pytest.raises(PublishError) as caught:
        pub.publish([make_row(1)])
    assert "query-token" not in str(caught.value) and str(port) not in str(caught.value)


def _certificate(name: str, key, issuer: str, signer, ca: bool) -> x509.Certificate:
    now = datetime.now(UTC)
    builder = (
        x509.CertificateBuilder()
        .subject_name(x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, name)]))
        .issuer_name(x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, issuer)]))
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - timedelta(days=1))
        .not_valid_after(now + timedelta(days=1))
        .add_extension(x509.BasicConstraints(ca=ca, path_length=None), critical=True)
        .add_extension(x509.SubjectKeyIdentifier.from_public_key(key.public_key()), critical=False)
        .add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key(signer.public_key()), critical=False)
    )
    usage = x509.KeyUsage(
        digital_signature=not ca, content_commitment=False, key_encipherment=False, data_encipherment=False,
        key_agreement=False, key_cert_sign=ca, crl_sign=ca, encipher_only=False, decipher_only=False,
    )
    builder = builder.add_extension(usage, critical=True)
    if not ca:
        address = x509.IPAddress(ipaddress.ip_address("127.0.0.1"))
        builder = builder.add_extension(x509.SubjectAlternativeName([address]), critical=False)
        builder = builder.add_extension(x509.ExtendedKeyUsage([ExtendedKeyUsageOID.SERVER_AUTH]), critical=False)
    return builder.sign(signer, hashes.SHA256())


def _authority(tmp_path: Path, name: str):
    """（CA 证书文件, CA 私钥）。"""
    key = ec.generate_private_key(ec.SECP256R1())
    cert = _certificate(name, key, name, key, ca=True)
    path = tmp_path / f"{name}.pem"
    path.write_bytes(cert.public_bytes(serialization.Encoding.PEM))
    return str(path), key


@pytest.fixture
def tls_receiver(tmp_path):
    ca_file, ca_key = _authority(tmp_path, "test-ca")
    key = ec.generate_private_key(ec.SECP256R1())
    cert = _certificate("127.0.0.1", key, "test-ca", ca_key, ca=False)
    pem = tmp_path / "server.pem"
    pem.write_bytes(
        cert.public_bytes(serialization.Encoding.PEM)
        + key.private_bytes(
            serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()
        )
    )
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(pem)
    server = _serve(context)
    yield server, ca_file
    _stop(server)


def test_https_with_private_ca(tmp_path, tls_receiver):
    server, ca_file = tls_receiver
    pub = build_publisher(_cfg(tmp_path, _url(server, "https"), ca_file=ca_file))
    for seq in (1, 2):
        pub.publish([make_row(seq, seq)])
    pub.close()
    assert [_verify(r) for r in server.requests] == [True, True]
    assert len({r["port"] for r in server.requests}) == 1


@pytest.mark.parametrize("trust", ["system", "other-ca"])
def test_https_with_untrusted_certificate_fails(tmp_path, tls_receiver, trust):
    server, _ = tls_receiver
    extra = {} if trust == "system" else {"ca_file": _authority(tmp_path, "other-ca")[0]}
    pub = build_publisher(_cfg(tmp_path, _url(server, "https"), **extra))
    with pytest.raises(PublishError, match="SSLCertVerificationError"):
        pub.publish([make_row(1)])
    assert server.requests == []


@pytest.mark.parametrize("content", ["", "not a certificate"])
def test_unreadable_ca_file_is_a_config_error(tmp_path, content):
    ca_file = tmp_path / "ca.pem"
    ca_file.write_text(content, encoding="utf-8")
    with pytest.raises(ConfigError, match="CA"):
        build_publisher(_cfg(tmp_path, "https://example.com/hooks", ca_file=str(ca_file)))


def _store_with_events(path: str, count: int) -> Store:
    store = Store(path)
    store.register("999", "sale_order")
    scope = Scope("999", "sale_order", "2026-09-28T01:00:00Z")
    events = [make_event(doc_id, str(5000 + doc_id)) for doc_id in range(1, count + 1)]
    store.commit_cycle(scope, "6000", [], events)
    return store


def test_outbox_resends_after_500_and_keeps_order(tmp_path, receiver):
    cfg = _cfg(tmp_path, _url(receiver))
    store = _store_with_events(cfg.state_path, 3)
    pub = build_publisher(cfg)
    loop = OutboxLoop(store, pub, cfg.publisher.batch, cfg.publisher.idle_seconds)
    receiver.statuses = [200, 500]
    assert loop.drain_once() == 1
    with pytest.raises(PublishError):
        loop.drain_once()
    assert store.outbox_size() == 2
    assert loop.drain_all() == 2
    assert [json.loads(r["body"])["id"] for r in receiver.requests] == [1, 2, 2, 3]
    pub.close()
    store.close()


def test_pending_event_is_sent_after_restart(tmp_path, receiver):
    cfg = _cfg(tmp_path, _url(receiver))
    store = _store_with_events(cfg.state_path, 1)
    pub = build_publisher(cfg)
    receiver.statuses = [503]
    with pytest.raises(PublishError):
        OutboxLoop(store, pub, cfg.publisher.batch, 1.0).drain_once()
    pub.close()
    store.close()

    store = Store(cfg.state_path)
    pub = build_publisher(cfg)
    assert OutboxLoop(store, pub, cfg.publisher.batch, 1.0).drain_all() == 1
    assert store.outbox_size() == 0
    first, second = receiver.requests
    assert first["headers"]["webhook-id"] == second["headers"]["webhook-id"]
    assert first["body"] == second["body"] and _verify(second)
    pub.close()
    store.close()


def _config_file(tmp_path: Path, url: str, **top) -> str:
    data = json.loads(json.dumps(BASE_CONF))
    data["state_path"] = str(tmp_path / "state" / "s.sqlite3")
    data["bridge"]["secret_file"] = _private(tmp_path / "secret", "ab" * 32)
    operator = {"acc": "999", "year": "2026", "operator": "op001", "password": "x"}
    data["accounts"][0]["operator_file"] = _private(tmp_path / "op.json", json.dumps(operator))
    data["publisher"] = {"kind": "http"}
    data["push"] = {"url": url, "secret_file": _private(tmp_path / "push.secret", SECRET)}
    data.update(top)
    return _private(tmp_path / "config.json", json.dumps(data))


def test_cli_check_reads_the_files_and_sends_nothing(tmp_path, receiver, capsys):
    path = _config_file(tmp_path, _url(receiver))
    assert main.main(["--config", path, "check"]) == main.EXIT_OK
    assert receiver.requests == []
    _private(tmp_path / "push.secret", "whsec_short")
    assert main.main(["--config", path, "check"]) == main.EXIT_CONFIG
    assert "push.secret_file" in capsys.readouterr().err


def test_cli_push_test_sends_one_signed_ping_without_state(tmp_path, receiver, capsys):
    path = _config_file(tmp_path, _url(receiver))
    assert main.main(["--config", path, "push-test"]) == main.EXIT_OK
    assert main.main(["--config", path, "push-test"]) == main.EXIT_OK
    first, second = receiver.requests
    event = json.loads(first["body"])
    assert (event["type"], event["kind"], event["id"], event["account"]) == ("test", "ping", 0, "999")
    assert event["prev"] is None and event["curr"] is None
    assert event["event_id"] == first["headers"]["webhook-id"]
    assert first["headers"]["webhook-id"] != second["headers"]["webhook-id"]
    assert _verify(first)
    assert event["event_id"] in capsys.readouterr().out
    assert not (tmp_path / "state").exists()


def test_cli_push_test_failure_exit_code(tmp_path, receiver, capsys):
    receiver.statuses = [500]
    assert main.main(["--config", _config_file(tmp_path, _url(receiver)), "push-test"]) == main.EXIT_FAIL
    err = capsys.readouterr().err
    assert "500" in err and "query-token" not in err


@pytest.mark.parametrize("timeout", [False, True])
def test_cli_push_test_without_an_answer_is_unknown(tmp_path, receiver, capsys, timeout):
    receiver.hanging = True
    if not timeout:
        receiver.hang.set()
    path = _config_file(tmp_path, _url(receiver))
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    data["push"]["timeout_seconds"] = 1
    _private(Path(path), json.dumps(data))
    assert main.main(["--config", path, "push-test"]) == main.EXIT_UNKNOWN == 7
    err = capsys.readouterr().err
    assert "结果未知" in err and "query-token" not in err
    assert len(receiver.requests) == 1


def test_cli_push_test_without_a_connection_is_not_delivered(tmp_path, capsys):
    with socket.socket() as free:
        free.bind(("127.0.0.1", 0))
        port = free.getsockname()[1]
        path = _config_file(tmp_path, f"http://127.0.0.1:{port}/x")
        assert main.main(["--config", path, "push-test"]) == main.EXIT_FAIL
    err = capsys.readouterr().err
    assert "未送达" in err and "结果未知" not in err


def test_cli_push_test_needs_http_publisher(tmp_path, capsys):
    path = _config_file(tmp_path, "http://example.com/hooks", publisher={"kind": "stdout"})
    assert main.main(["--config", path, "push-test"]) == main.EXIT_CONFIG
    assert "publisher.kind=http" in capsys.readouterr().err


def test_service_start_check_does_not_import_redis(tmp_path, receiver):
    """装没装 redis 库、有没有 Redis 服务都不影响 HTTP 推送。"""
    path = _config_file(tmp_path, _url(receiver))
    code = (
        "import sys; sys.modules['redis'] = None\n"
        "from u8co_events.main import main\n"
        "sys.exit(main(['--config', sys.argv[1], 'check']) or main(['--config', sys.argv[1], 'push-test']))"
    )
    env = dict(os.environ, PYTHONPATH=os.pathsep.join((str(EVENTS_DIR), str(EVENTS_DIR.parent))), PYTHONUTF8="1")
    done = subprocess.run([sys.executable, "-c", code, path], env=env, capture_output=True, timeout=60)
    assert done.returncode == 0, done.stderr.decode("utf-8", "replace")
    assert len(receiver.requests) == 1
