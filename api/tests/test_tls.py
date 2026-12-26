"""HTTPS：证书与私钥的启动检查、健康检查字段、PFX 导入。"""

from __future__ import annotations

import io
import os
import stat
import ssl
import sys
from datetime import datetime, timedelta, timezone
from types import SimpleNamespace

import pytest
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.serialization import pkcs12
from cryptography.x509.oid import NameOID
from fastapi.testclient import TestClient
from support import settings as make_settings
from u8co_api import cli, healthcheck, main, secure_files, tls_import
from u8co_api.config import load_settings
from u8co_api.main import AppDeps, create_app
from u8co_api.secure_files import win_grants
from u8co_api.tls import TlsSettings, load_tls

PEM = serialization.Encoding.PEM


def _pair(days: float = 365):
    key = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "api.example.com")])
    now = datetime.now(timezone.utc)
    builder = x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
    builder = builder.serial_number(x509.random_serial_number())
    builder = builder.not_valid_before(now - timedelta(days=30)).not_valid_after(now + timedelta(days=days))
    return key, builder.sign(key, hashes.SHA256())


def _key_pem(key, password: str = "") -> bytes:
    crypt = serialization.BestAvailableEncryption(password.encode()) if password else serialization.NoEncryption()
    return key.private_bytes(PEM, serialization.PrivateFormat.PKCS8, crypt)


def _private(path, data: bytes) -> str:
    path.write_bytes(data)
    path.chmod(0o600)
    return str(path)


def _env(tmp_path, days: float = 365, password: str = "") -> dict:
    key, cert = _pair(days)
    env = {
        "U8CO_TLS_CERT_FILE": _private(tmp_path / "server.crt", cert.public_bytes(PEM)),
        "U8CO_TLS_KEY_FILE": _private(tmp_path / "server.key", _key_pem(key, password)),
    }
    if password:
        env["U8CO_TLS_KEY_PASSWORD_FILE"] = _private(tmp_path / "server.pass", (password + "\n").encode())
    return env


def _refused(env: dict, text: str) -> None:
    with pytest.raises(SystemExit, match=text):
        load_tls(env)


def test_unset_means_plain_http() -> None:
    assert load_tls({}) is None


@pytest.mark.parametrize("password", ["", "p4ss word"])
def test_valid_pair_loads(tmp_path, password: str) -> None:
    found = load_tls(_env(tmp_path, password=password))
    assert found is not None
    assert found.health() == {}
    assert found.uvicorn_options()["ssl_keyfile_password"] == (password or None)
    assert not password or password not in repr(found)


@pytest.mark.parametrize("name", ["U8CO_TLS_CERT_FILE", "U8CO_TLS_KEY_FILE"])
def test_half_configured_is_refused(tmp_path, name: str) -> None:
    env = _env(tmp_path)
    del env[name]
    _refused(env, "必须同时设置")


def test_expired_and_mismatched_are_refused(tmp_path) -> None:
    _refused(_env(tmp_path, days=-1), "已过期")
    env = _env(tmp_path)
    env["U8CO_TLS_KEY_FILE"] = _private(tmp_path / "other.key", _key_pem(_pair()[0]))
    _refused(env, "不匹配")


def test_wrong_or_missing_password_is_refused(tmp_path) -> None:
    env = _env(tmp_path, password="right")
    _private(tmp_path / "server.pass", b"wrong")
    _refused(env, "读不出私钥")
    del env["U8CO_TLS_KEY_PASSWORD_FILE"]
    _refused(env, "读不出私钥")


@pytest.mark.skipif(sys.platform == "win32", reason="用权限位造放宽的文件；Windows 见 test_private_file")
def test_exposed_key_is_refused(tmp_path) -> None:
    env = _env(tmp_path)
    os.chmod(env["U8CO_TLS_KEY_FILE"], 0o644)
    _refused(env, "开放")


def test_expiry_within_thirty_days_shows_in_health() -> None:
    now = datetime(2026, 1, 1, tzinfo=timezone.utc)
    settings = TlsSettings("c", "k", now + timedelta(days=30))
    assert settings.health(now) == {"tls_cert": "expiring", "tls_cert_expires_at": "2026-01-31T00:00:00Z"}
    assert settings.health(now - timedelta(seconds=1)) == {}
    assert settings.health(now + timedelta(days=31))["tls_cert"] == "expired"


def test_healthz_reports_expiring_certificate(tmp_path) -> None:
    tls = load_tls(_env(tmp_path, days=10))
    client = TestClient(create_app(AppDeps(settings=make_settings(tls=tls))))
    assert client.get("/healthz").json()["tls_cert"] == "expiring"


def test_settings_read_the_variables(tmp_path, monkeypatch) -> None:
    for name, value in _env(tmp_path).items():
        monkeypatch.setenv(name, value)
    assert load_settings().tls is not None


def test_main_passes_certificate_to_uvicorn(tmp_path, monkeypatch) -> None:
    import uvicorn

    seen: dict = {}
    monkeypatch.setattr(uvicorn, "run", lambda app, **kwargs: seen.update(kwargs))
    env = _env(tmp_path)
    for name, value in env.items():
        monkeypatch.setenv(name, value)
    main.main()
    assert seen["ssl_certfile"] == env["U8CO_TLS_CERT_FILE"]
    assert seen["ssl_keyfile"] == env["U8CO_TLS_KEY_FILE"]


def test_healthcheck_uses_https_when_configured(monkeypatch) -> None:
    seen: list[str] = []

    class Opener:
        def open(self, url: str, timeout: int):
            seen.append(url)
            raise OSError

    monkeypatch.setattr(healthcheck.urllib.request, "build_opener", lambda *handlers: Opener())
    assert healthcheck.main() == 1
    monkeypatch.setenv("U8CO_TLS_CERT_FILE", "server.crt")
    assert healthcheck.main() == 1
    assert [url.split(":")[0] for url in seen] == ["http", "https"]


def test_healthcheck_prints_the_reply(monkeypatch, capsys) -> None:
    class Reply(io.BytesIO):
        status = 200

    class Opener:
        def open(self, url: str, timeout: int):
            return Reply(b'{"ok":true,"bridge":"refused"}')

    monkeypatch.setattr(healthcheck.urllib.request, "build_opener", lambda *handlers: Opener())
    assert healthcheck.main() == 0
    assert capsys.readouterr().out == '{"ok":true,"bridge":"refused"}\n'


@pytest.mark.parametrize(
    ("listen", "asked"),
    [("", "127.0.0.1"), ("0.0.0.0", "127.0.0.1"), ("::", "[::1]"), ("192.0.2.10", "192.0.2.10"), ("2001:db8::10", "[2001:db8::10]")],
)
def test_healthcheck_asks_the_listen_address(monkeypatch, listen: str, asked: str) -> None:
    seen: list[str] = []

    class Opener:
        def open(self, url: str, timeout: int):
            seen.append(url)
            raise OSError

    monkeypatch.setattr(healthcheck.urllib.request, "build_opener", lambda *handlers: Opener())
    monkeypatch.setenv("U8CO_API_HOST", listen)
    monkeypatch.delenv("U8CO_API_PORT", raising=False)
    monkeypatch.delenv("U8CO_TLS_CERT_FILE", raising=False)
    assert healthcheck.main() == 1
    assert seen == [f"http://{asked}:8080/healthz"]


def _pfx(tmp_path, password: str, days: float = 365) -> str:
    key, cert = _pair(days)
    crypt = serialization.BestAvailableEncryption(password.encode()) if password else serialization.NoEncryption()
    path = tmp_path / "server.pfx"
    path.write_bytes(pkcs12.serialize_key_and_certificates(b"api", key, cert, [_pair()[1]], crypt))
    return str(path)


def _import(tmp_path, pfx: str, *extra: str) -> int:
    out = ["--cert", str(tmp_path / "out.crt"), "--key", str(tmp_path / "out.key")]
    return tls_import.main(["import-pfx", pfx, *out, *extra])


def test_import_pfx_writes_a_usable_pair(tmp_path, monkeypatch, capsys) -> None:
    monkeypatch.setattr(sys, "stdin", io.StringIO("秘密 1\n"))
    assert _import(tmp_path, _pfx(tmp_path, "秘密 1"), "--password-file", "-") == 0
    env = {"U8CO_TLS_CERT_FILE": str(tmp_path / "out.crt"), "U8CO_TLS_KEY_FILE": str(tmp_path / "out.key")}
    assert load_tls(env) is not None
    assert (tmp_path / "out.crt").read_text(encoding="ascii").count("BEGIN CERTIFICATE") == 2
    ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(env["U8CO_TLS_CERT_FILE"], env["U8CO_TLS_KEY_FILE"])
    assert "秘密" not in capsys.readouterr().out
    assert sorted(p.name for p in tmp_path.iterdir()) == ["out.crt", "out.key", "server.pfx"]


@pytest.mark.skipif(sys.platform == "win32", reason="Windows 的权限见 test_windows_import_restricts_acl")
def test_import_pfx_files_are_private(tmp_path) -> None:
    assert _import(tmp_path, _pfx(tmp_path, "")) == 0
    assert (tmp_path / "out.key").stat().st_mode & 0o777 == 0o600
    assert (tmp_path / "out.crt").stat().st_mode & 0o777 == 0o600


@pytest.mark.skipif(sys.platform != "win32", reason="需要 Windows 的 DACL")
def test_windows_import_restricts_acl(tmp_path) -> None:
    assert _import(tmp_path, _pfx(tmp_path, "")) == 0
    env = {"U8CO_TLS_CERT_FILE": str(tmp_path / "out.crt"), "U8CO_TLS_KEY_FILE": str(tmp_path / "out.key")}
    assert load_tls(env) is not None


def test_import_pfx_failures_write_nothing(tmp_path, capsys) -> None:
    pfx = _pfx(tmp_path, "right")
    assert _import(tmp_path, pfx) == 1
    assert "口令错误" in capsys.readouterr().err
    assert _import(tmp_path, _pfx(tmp_path, "", days=-1)) == 1
    assert "已过期" in capsys.readouterr().err
    assert not (tmp_path / "out.key").exists()


def test_windows_grants() -> None:
    user = "S-1-5-21-1-2-3-1001"
    base = ["*S-1-5-18:(F)", "*S-1-5-32-544:(F)"]
    assert win_grants(True, user, ["NT SERVICE\\u8co-api"]) == [*base, "NT SERVICE\\u8co-api:(R)"]
    assert win_grants(False, user, []) == [*base, f"*{user}:(F)"]
    assert win_grants(False, "S-1-5-18", []) == base


def test_tls_subcommand_exit_code(tmp_path) -> None:
    assert cli.main(["tls", "import-pfx", str(tmp_path / "none.pfx"), "--cert", "c", "--key", "k"]) == 1


def test_failed_replacement_keeps_the_old_pair(tmp_path, monkeypatch, capsys) -> None:
    assert _import(tmp_path, _pfx(tmp_path, "")) == 0
    before = {name: (tmp_path / name).read_bytes() for name in ("out.crt", "out.key")}
    real = os.replace

    def locked(source, target, **folders) -> None:
        # 证书换新这一步失败：私钥此时已经换过。
        if str(target).endswith("out.crt") and os.path.basename(str(source)) == "new":
            raise PermissionError(13, "locked")
        real(source, target, **folders)

    def locked_win(temp: str, target: str) -> None:
        if target.endswith("out.crt") and temp.endswith("new"):
            raise PermissionError(13, "locked")
        real_win(temp, target)

    real_win = secure_files._win_replace
    monkeypatch.setattr(os, "replace", locked)
    monkeypatch.setattr(secure_files, "_win_replace", locked_win)
    assert _import(tmp_path, _pfx(tmp_path, "")) == 1
    assert "写入失败" in capsys.readouterr().err
    assert {name: (tmp_path / name).read_bytes() for name in before} == before
    assert sorted(p.name for p in tmp_path.iterdir()) == ["out.crt", "out.key", "server.pfx"]


def test_failed_first_import_leaves_nothing(tmp_path) -> None:
    (tmp_path / "out.crt").mkdir()
    assert _import(tmp_path, _pfx(tmp_path, "")) == 1
    assert sorted(p.name for p in tmp_path.iterdir()) == ["out.crt", "server.pfx"]


@pytest.mark.parametrize(("cert", "key"), [("same.pem", "same.pem"), ("server.pfx", "out.key")])
def test_import_refuses_identical_paths(tmp_path, cert: str, key: str) -> None:
    pfx = _pfx(tmp_path, "")
    with pytest.raises(SystemExit) as done:
        tls_import.main(["import-pfx", pfx, "--cert", str(tmp_path / cert), "--key", str(tmp_path / key)])
    assert done.value.code == 2
    assert [p.name for p in tmp_path.iterdir()] == ["server.pfx"]


def _owned_by(real, uid: int):
    """打开着的普通文件报成属于 uid，目录照实。"""

    def fstat(fd: int) -> os.stat_result:
        found = real(fd)
        if not stat.S_ISREG(found.st_mode):
            return found
        return os.stat_result((found.st_mode, 0, 0, 1, uid, 0, 0, 0, 0, 0))

    return fstat


@pytest.mark.skipif(os.name != "posix", reason="属主只在 POSIX 上有意义")
def test_renewal_as_root_keeps_the_owner(tmp_path, monkeypatch) -> None:
    assert _import(tmp_path, _pfx(tmp_path, "")) == 0
    owner = (tmp_path / "out.key").stat()
    changed: list = []
    real = os.fstat
    as_root = _owned_by(real, 0)
    monkeypatch.setattr(secure_files.os, "fstat", as_root)
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: changed.append((uid, gid)))
    assert _import(tmp_path, _pfx(tmp_path, "")) == 0
    assert changed == [(owner.st_uid, owner.st_gid)] * 2


@pytest.mark.skipif(os.name != "posix", reason="属主只在 POSIX 上有意义")
def test_replacing_another_users_file_without_rights_changes_nothing(tmp_path, monkeypatch, capsys) -> None:
    assert _import(tmp_path, _pfx(tmp_path, "")) == 0
    before = (tmp_path / "out.key").read_bytes()

    def denied(fd, uid, gid):
        raise PermissionError(1, "Operation not permitted")

    real = os.fstat
    other = _owned_by(real, 54321)
    monkeypatch.setattr(secure_files.os, "fstat", other)
    monkeypatch.setattr(os, "fchown", denied)
    assert _import(tmp_path, _pfx(tmp_path, "")) == 1
    assert "属主或 root" in capsys.readouterr().err
    assert (tmp_path / "out.key").read_bytes() == before
    assert sorted(p.name for p in tmp_path.iterdir()) == ["out.crt", "out.key", "server.pfx"]


def test_windows_restricts_the_folder_before_the_key_file_exists(tmp_path, monkeypatch) -> None:
    calls: list = []

    def restrict(path: str, read_accounts, inherit: bool = False) -> None:
        inside = os.path.join(path, "new") if inherit else path
        calls.append((inherit, os.path.exists(inside), os.path.getsize(inside) if os.path.exists(inside) else 0))

    monkeypatch.setattr(secure_files, "sys", SimpleNamespace(platform="win32"))
    monkeypatch.setattr(secure_files, "_win_restrict", restrict)
    secure_files.write(str(tmp_path / "out.key"), b"secret")
    # 先收紧目录（文件还不存在），再收紧空文件，最后写内容。
    assert calls == [(True, False, 0), (False, True, 0)]
    assert (tmp_path / "out.key").read_bytes() == b"secret"
    assert [p.name for p in tmp_path.iterdir()] == ["out.key"]
    grants = win_grants(True, "S-1-5-18", ["app"], inherit=True)
    assert grants == ["*S-1-5-18:(OI)(CI)(F)", "*S-1-5-32-544:(OI)(CI)(F)", "app:(OI)(CI)(R)"]
