"""u8co-api setup 的 HTTPS 证书配置：PEM 导入、PFX 导入、自签名生成与关闭。

复用 tls.py 和 tls_import.py 的校验与提取逻辑；生成的证书与私钥存放在部署目录的 config/server.crt 与 config/server.key。
"""

from __future__ import annotations

import argparse
import ipaddress
import os
import re
from collections.abc import Mapping
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID

from u8co_api import managed_dir, tls, tls_import
from u8co_api.setup_ask import secret_text
from u8co_api.setup_dir import COMPOSE, Layout, SetupError, service_read_error

_PEM_LIMIT = 1 << 20
_SELF_SIGNED_DAYS = 3650
_DNS_LABEL = re.compile(r"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\Z")


@dataclass(frozen=True)
class TlsPlan:
    """本次 setup 对 HTTPS 的变更：clear=True 表示清除 TLS 设置，否则写入 cert_pem / key_pem。"""

    clear: bool = False
    cert_pem: bytes = b""
    key_pem: bytes = field(default=b"", repr=False)


def collect_tls(args: argparse.Namespace, found: Layout) -> TlsPlan | None:
    """解析并校验 --tls-* / --no-tls 参数；未指定任何 TLS 选项时返回 None。"""
    has_cert, has_key = bool(args.tls_cert), bool(args.tls_key)
    has_pair = has_cert or has_key
    has_pfx = bool(args.tls_pfx)
    has_self = bool(args.tls_self_signed)
    has_no_tls = bool(args.no_tls)

    if args.tls_pfx_password_file and not has_pfx:
        raise SetupError("--tls-pfx-password-file 须与 --tls-pfx 配合使用")
    if sum((has_pair, has_pfx, has_self, has_no_tls)) > 1:
        raise SetupError("--tls-cert/--tls-key、--tls-pfx、--tls-self-signed 与 --no-tls 不能同时使用")
    if has_pair and not (has_cert and has_key):
        raise SetupError("--tls-cert 与 --tls-key 必须同时提供")
    if has_no_tls:
        return TlsPlan(clear=True)
    if has_pair:
        return _from_pem(_resolve(args.tls_cert, found), _resolve(args.tls_key, found))
    if has_pfx:
        return _from_pfx(_resolve(args.tls_pfx, found), args.tls_pfx_password_file, found)
    if has_self:
        return _self_signed(args.tls_self_signed)
    return None


def tls_env_values(found: Layout, plan_tls: TlsPlan | None) -> dict[str, str | None]:
    """根据 TlsPlan 生成要写入或清除（None）的 .env 键值。"""
    if plan_tls is None:
        return {}
    if plan_tls.clear:
        return {
            managed_dir.TLS_CERT_SETTING: None,
            managed_dir.TLS_KEY_SETTING: None,
            managed_dir.TLS_KEY_PASSWORD_SETTING: None,
        }
    cert_path = f"/{managed_dir.TLS_CERT}" if found.runtime == COMPOSE else found.path(*managed_dir.TLS_CERT.split("/"))
    key_path = f"/{managed_dir.TLS_KEY}" if found.runtime == COMPOSE else found.path(*managed_dir.TLS_KEY.split("/"))
    return {
        managed_dir.TLS_CERT_SETTING: cert_path,
        managed_dir.TLS_KEY_SETTING: key_path,
        managed_dir.TLS_KEY_PASSWORD_SETTING: None,
    }


def tls_enabled(env: Mapping[str, str], plan_tls: TlsPlan | None) -> bool:
    if plan_tls is not None:
        return not plan_tls.clear
    return bool(env.get(managed_dir.TLS_CERT_SETTING, "").strip())


def _resolve_tls_env(found: Layout, env: Mapping[str, str]) -> dict[str, str]:
    keys = (managed_dir.TLS_CERT_SETTING, managed_dir.TLS_KEY_SETTING, managed_dir.TLS_KEY_PASSWORD_SETTING)
    resolved: dict[str, str] = {}
    for name in keys:
        value = env.get(name, "").strip()
        if not value:
            continue
        rel = managed_dir.relative(found, value)
        resolved[name] = found.path(*rel.split("/")) if rel else value
    return resolved


def check_tls(found: Layout, env: Mapping[str, str]) -> list[tuple[str, str]]:
    """核对 .env 中配置的 HTTPS 证书与私钥，返回 [(level_key, text)]。未配置时返回空列表。"""
    resolved = _resolve_tls_env(found, env)
    if not resolved:
        return []
    try:
        settings = tls.load_tls(resolved)
    except SystemExit as exc:
        return [("fail", str(exc))]
    if settings is None:
        return []
    problems = _service_problems(found, resolved)
    if problems:
        return problems
    health = settings.health()
    if health.get("tls_cert") == "expiring":
        return [("warn", f"HTTPS 证书即将到期（到期时间 {health['tls_cert_expires_at']}）")]
    return [("ok", "HTTPS 证书与私钥有效")]


def _service_problems(found: Layout, resolved: Mapping[str, str]) -> list[tuple[str, str]]:
    wanted: dict[str, bool] = {}
    for setting, private in (
        (managed_dir.TLS_CERT_SETTING, False),
        (managed_dir.TLS_KEY_SETTING, True),
        (managed_dir.TLS_KEY_PASSWORD_SETTING, True),
    ):
        path = resolved.get(setting, "")
        if path:
            wanted[path] = wanted.get(path, False) or private
    errors = (service_read_error(found, path, private=priv) for path, priv in wanted.items())
    return [("fail", text) for text in errors if text]


def _resolve(path: str, found: Layout) -> str:
    return path if os.path.exists(path) else found.path(path)


def _read_pem(path: str, option: str) -> bytes:
    try:
        with open(path, "rb") as handle:
            data = handle.read(_PEM_LIMIT + 1)
    except OSError as exc:
        raise SetupError(f"无法读取 {option} 指定的文件 {path}（{exc.strerror or exc}）") from None
    if len(data) > _PEM_LIMIT:
        raise SetupError(f"{option} 指定的文件超过 1 MiB")
    return data


def _from_pem(cert_path: str, key_path: str) -> TlsPlan:
    cert_pem = _read_pem(cert_path, "--tls-cert")
    key_pem = _read_pem(key_path, "--tls-key")
    try:
        tls.verify_pem_pair(cert_pem, key_pem, "--tls-cert")
    except SystemExit as exc:
        raise SetupError(str(exc)) from None
    return TlsPlan(cert_pem=cert_pem, key_pem=key_pem)


def _from_pfx(pfx_path: str, password_file: str, found: Layout) -> TlsPlan:
    password = ""
    if password_file:
        source = "-" if password_file == "-" else _resolve(password_file, found)
        password = secret_text(source, "--tls-pfx-password-file")
    try:
        cert_pem, key_pem, _ = tls_import.extract_pfx(pfx_path, password)
    except SystemExit as exc:
        raise SetupError(str(exc)) from None
    return TlsPlan(cert_pem=cert_pem, key_pem=key_pem)


def _parse_san(raw: str) -> tuple[str, list[x509.GeneralName]]:
    items = [part.strip() for part in raw.split(",") if part.strip()]
    if not items:
        raise SetupError("--tls-self-signed 至少须提供一个主机名或 IP 地址")
    entries: list[x509.GeneralName] = []
    for item in items:
        entries.append(_san_entry(item))
    return items[0], entries


def _san_entry(item: str) -> x509.GeneralName:
    try:
        return x509.IPAddress(ipaddress.ip_address(item))
    except ValueError:
        pass
    host = item.rstrip(".")
    labels = host.split(".")
    if not host or len(host) > 253 or not all(_DNS_LABEL.match(label) for label in labels):
        raise SetupError(f"--tls-self-signed 包含无效的主机名或 IP：{item}")
    return x509.DNSName(host)


def _self_signed(raw: str) -> TlsPlan:
    common_name, san_entries = _parse_san(raw)
    key = ec.generate_private_key(ec.SECP256R1())
    subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, common_name)])
    now = datetime.now(timezone.utc)
    builder = (
        x509.CertificateBuilder()
        .subject_name(subject)
        .issuer_name(subject)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - timedelta(minutes=5))
        .not_valid_after(now + timedelta(days=_SELF_SIGNED_DAYS))
        .add_extension(x509.SubjectAlternativeName(san_entries), critical=False)
        .add_extension(x509.BasicConstraints(ca=False, path_length=None), critical=True)
        .add_extension(
            x509.KeyUsage(
                digital_signature=True,
                content_commitment=False,
                key_encipherment=False,
                data_encipherment=False,
                key_agreement=False,
                key_cert_sign=False,
                crl_sign=False,
                encipher_only=False,
                decipher_only=False,
            ),
            critical=True,
        )
        .add_extension(x509.ExtendedKeyUsage([ExtendedKeyUsageOID.SERVER_AUTH]), critical=False)
    )
    cert = builder.sign(key, hashes.SHA256())
    pem = serialization.Encoding.PEM
    cert_pem = cert.public_bytes(pem)
    key_pem = key.private_bytes(pem, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
    return TlsPlan(cert_pem=cert_pem, key_pem=key_pem)
