"""u8co-api setup 的 HTTPS 证书选项：PEM、PFX、自签、更换与关闭。"""

from __future__ import annotations

import errno
import json
import os
from datetime import datetime, timedelta, timezone

import pytest
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.serialization import pkcs12
from cryptography.x509.oid import NameOID
from tests.test_setup import _connect, _env, _mode, _setup
from u8co_api import secure_folder, setup_dir, tls
from tests import test_setup_options as shared

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")
PEM = serialization.Encoding.PEM
bridge, owners, published_image = shared.bridge, shared.owners, shared.published_image


def _make_cert(days: int = 365, cn: str = "api.example.com"):
    key = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, cn)])
    now = datetime.now(timezone.utc)
    cert = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - timedelta(days=30))
        .not_valid_after(now + timedelta(days=days))
        .sign(key, hashes.SHA256())
    )
    return key, cert


def test_tls_pem_and_rerun_and_no_tls(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url)
    key, cert = _make_cert()
    src_crt = tmp_path / "src.crt"
    src_key = tmp_path / "src.key"
    src_crt.write_bytes(cert.public_bytes(PEM))
    src_key.write_bytes(key.private_bytes(PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))

    assert _setup(tmp_path, "--tls-cert", str(src_crt), "--tls-key", str(src_key), "--listen", "0.0.0.0:8443") == 0
    out = capsys.readouterr().out
    assert "https://" in out and "明文 HTTP" not in out
    env = _env(tmp_path)
    assert env["U8CO_TLS_CERT_FILE"] == str(tmp_path / "config/server.crt")
    assert env["U8CO_TLS_KEY_FILE"] == str(tmp_path / "config/server.key")
    assert _mode(tmp_path / "config/server.crt") == 0o644
    assert _mode(tmp_path / "config/server.key") == 0o400
    assert tls.load_tls(env) is not None

    # 重复运行不带 TLS 参数：保留所有 TLS 配置与文件不变。
    before_crt = (tmp_path / "config/server.crt").read_bytes()
    before_key = (tmp_path / "config/server.key").read_bytes()
    assert _setup(tmp_path, "--json") == 0
    rerun = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert rerun["ok"] is True and rerun["url"] == "https://0.0.0.0:8443"
    assert (tmp_path / "config/server.crt").read_bytes() == before_crt
    assert (tmp_path / "config/server.key").read_bytes() == before_key

    # --no-tls 清除环境变量。
    assert _setup(tmp_path, "--no-tls", "--json") == 0
    cleared = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert cleared["ok"] is True and cleared["url"] == "http://0.0.0.0:8443"
    env_after = _env(tmp_path)
    assert "U8CO_TLS_CERT_FILE" not in env_after and "U8CO_TLS_KEY_FILE" not in env_after


def test_tls_pfx_with_and_without_password(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    key, cert = _make_cert()
    pfx_plain = tmp_path / "plain.pfx"
    pfx_plain.write_bytes(pkcs12.serialize_key_and_certificates(b"srv", key, cert, None, serialization.NoEncryption()))
    assert _setup(tmp_path, "--tls-pfx", str(pfx_plain)) == 0
    assert tls.load_tls(_env(tmp_path)) is not None

    pfx_enc = tmp_path / "enc.pfx"
    pfx_enc.write_bytes(
        pkcs12.serialize_key_and_certificates(b"srv", key, cert, None, serialization.BestAvailableEncryption(b"pw-9"))
    )
    pw_file = tmp_path / "pfx.pass"
    pw_file.write_text("pw-9\n", encoding="utf-8")
    assert _setup(tmp_path, "--tls-pfx", str(pfx_enc), "--tls-pfx-password-file", str(pw_file)) == 0
    assert tls.load_tls(_env(tmp_path)) is not None
    capsys.readouterr()


def test_tls_self_signed_san_and_compose_paths(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, "--tls-self-signed", "u8.example.com,192.0.2.10,2001:db8::10", runtime="compose")
    env = _env(tmp_path)
    assert env["U8CO_TLS_CERT_FILE"] == "/config/server.crt"
    assert env["U8CO_TLS_KEY_FILE"] == "/config/server.key"
    service = (setup_dir.SERVICE_UID, setup_dir.SERVICE_UID)
    assert owners[str(tmp_path / "config/server.key")] == service and _mode(tmp_path / "config/server.key") == 0o400

    loaded_cert = x509.load_pem_x509_certificate((tmp_path / "config/server.crt").read_bytes())
    assert isinstance(loaded_cert.public_key(), ec.EllipticCurvePublicKey)
    assert loaded_cert.public_key().curve.name == "secp256r1"
    delta = loaded_cert.not_valid_after_utc - loaded_cert.not_valid_before_utc
    assert 3649 <= delta.days <= 3652
    san = loaded_cert.extensions.get_extension_for_class(x509.SubjectAlternativeName).value
    assert "u8.example.com" in san.get_values_for_type(x509.DNSName)
    ips = {str(ip) for ip in san.get_values_for_type(x509.IPAddress)}
    assert ips == {"192.0.2.10", "2001:db8::10"}
    capsys.readouterr()


def test_tls_invalid_inputs_are_refused(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    key_a, cert_a = _make_cert()
    key_b, cert_expired = _make_cert(days=-5)
    crt_a = tmp_path / "a.crt"
    key_b_file = tmp_path / "b.key"
    crt_exp = tmp_path / "exp.crt"
    crt_a.write_bytes(cert_a.public_bytes(PEM))
    key_b_file.write_bytes(key_b.private_bytes(PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
    crt_exp.write_bytes(cert_expired.public_bytes(PEM))

    assert _setup(tmp_path, "--tls-cert", str(crt_a), "--tls-key", str(key_b_file)) == 1
    assert "不匹配" in capsys.readouterr().err
    assert _setup(tmp_path, "--tls-cert", str(crt_exp), "--tls-key", str(key_b_file)) == 1
    assert "已过期" in capsys.readouterr().err
    assert _setup(tmp_path, "--tls-self-signed", "bad host!") == 1
    assert "无效" in capsys.readouterr().err


def test_tls_rotation_failure_restores_previous_pair_and_keeps_env(tmp_path, bridge, monkeypatch, capsys):
    _connect(tmp_path, bridge.url)
    key_a, cert_a = _make_cert(cn="a.example.com")
    key_b, cert_b = _make_cert(cn="b.example.com")
    for tag, key, cert in (("a", key_a, cert_a), ("b", key_b, cert_b)):
        (tmp_path / f"{tag}.crt").write_bytes(cert.public_bytes(PEM))
        (tmp_path / f"{tag}.key").write_bytes(
            key.private_bytes(PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
        )
    assert _setup(tmp_path, "--tls-cert", str(tmp_path / "a.crt"), "--tls-key", str(tmp_path / "a.key")) == 0
    before_crt = (tmp_path / "config/server.crt").read_bytes()
    before_key = (tmp_path / "config/server.key").read_bytes()
    before_env = (tmp_path / ".env").read_bytes()

    real_move = secure_folder.Folder.move

    def fail_on_key(folder, name, into, new):
        if name == "new" and new == "server.key":
            raise OSError(errno.ENOSPC, "磁盘已满")
        real_move(folder, name, into, new)

    monkeypatch.setattr(secure_folder.Folder, "move", fail_on_key)
    assert _setup(tmp_path, "--tls-cert", str(tmp_path / "b.crt"), "--tls-key", str(tmp_path / "b.key"), "--listen", "0.0.0.0:8443") == 1
    assert (tmp_path / "config/server.crt").read_bytes() == before_crt
    assert (tmp_path / "config/server.key").read_bytes() == before_key
    assert (tmp_path / ".env").read_bytes() == before_env
    assert tls.load_tls(_env(tmp_path)) is not None
    capsys.readouterr()


def test_check_tls_requires_service_readability(tmp_path, bridge, owners, capsys):
    _connect(tmp_path, bridge.url)
    _setup(tmp_path, "--tls-self-signed", "u8.example.com", runtime="compose")
    capsys.readouterr()
    code = _setup(tmp_path, "--check", runtime="compose")
    out = capsys.readouterr().out
    if os.getuid() != setup_dir.SERVICE_UID:
        assert code == 1 and "[失败] 服务账户无法读取 config/server.key" in out
        assert "HTTPS 证书与私钥有效" not in out

    # 直接部署以 root 检查其他服务账户时，私钥和不可全局读的证书均须可由服务账户读取。
    native = tmp_path / "native"
    native.mkdir()
    _connect(native, bridge.url)
    assert _setup(native, "--tls-self-signed", "u8.example.com") == 0
    (native / "config/server.crt").chmod(0o400)
    capsys.readouterr()
    code_n = _setup(native, "--check", "--owner", str(os.getuid() + 1))
    out_n = capsys.readouterr().out
    assert code_n == 1
    assert "[失败] 服务账户无法读取 config/server.key" in out_n
    assert "[失败] 服务账户无法读取 config/server.crt" in out_n
    assert "HTTPS 证书与私钥有效" not in out_n


def test_no_tls_on_external_listener_warns_in_json_and_text(tmp_path, bridge, capsys):
    _connect(tmp_path, bridge.url)
    assert _setup(tmp_path, "--tls-self-signed", "u8.example.com", "--listen", "0.0.0.0:8443") == 0
    capsys.readouterr()

    assert _setup(tmp_path, "--no-tls", "--json") == 0
    doc = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert doc["ok"] is True and doc["url"] == "http://0.0.0.0:8443"
    assert any(row["level"] == "warn" and "明文 HTTP" in row["text"] for row in doc["checks"])

    assert _setup(tmp_path, "--check", "--json") == 0
    chk = json.loads(capsys.readouterr().out.splitlines()[-1])
    assert any(row["level"] == "warn" and "明文 HTTP" in row["text"] for row in chk["checks"])

    assert _setup(tmp_path, "--no-tls") == 0
    out = capsys.readouterr().out
    assert out.count("明文 HTTP") == 1 and "[警告] 对外监听明文 HTTP" in out
