"""HTTPS：U8CO_TLS_CERT_FILE、U8CO_TLS_KEY_FILE、U8CO_TLS_KEY_PASSWORD_FILE 的读取与启动检查。

证书和私钥都是 PEM。任何问题（只设了一半、读不出、权限过宽、不匹配、过期）进程都起不来，不会退回明文。
"""

from __future__ import annotations

import os
import ssl
from collections.abc import Mapping
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone

from cryptography import x509
from cryptography.hazmat.primitives import serialization

from u8co_api.private_file import private_enough, read_password_file

EXPIRY_WARNING = timedelta(days=30)
_PEM_LIMIT = 1 << 20


@dataclass(frozen=True)
class TlsSettings:
    cert_file: str
    key_file: str
    expires_at: datetime
    password: str = field(default="", repr=False)

    def health(self, now: datetime | None = None) -> dict:
        """健康检查里的字段：30 天内到期为 expiring，已到期为 expired，否则没有。"""
        moment = now or datetime.now(timezone.utc)
        if self.expires_at - moment > EXPIRY_WARNING:
            return {}
        state = "expired" if self.expires_at <= moment else "expiring"
        return {"tls_cert": state, "tls_cert_expires_at": utc_text(self.expires_at)}

    def uvicorn_options(self) -> dict:
        return {
            "ssl_certfile": self.cert_file,
            "ssl_keyfile": self.key_file,
            "ssl_keyfile_password": self.password or None,
        }


def utc_text(value: datetime) -> str:
    return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def load_tls(environ: Mapping[str, str]) -> TlsSettings | None:
    """没设任何 U8CO_TLS_* 时返回 None（明文 HTTP）。"""
    names = ("U8CO_TLS_CERT_FILE", "U8CO_TLS_KEY_FILE", "U8CO_TLS_KEY_PASSWORD_FILE")
    cert_file, key_file, password_file = (environ.get(name, "").strip() for name in names)
    if not (cert_file or key_file or password_file):
        return None
    if not cert_file or not key_file:
        raise SystemExit("U8CO_TLS_CERT_FILE 和 U8CO_TLS_KEY_FILE 必须同时设置")
    password = _password(password_file)
    leaf = _leaf(cert_file)
    key = _private_key(key_file, password)
    if _public_der(leaf.public_key()) != _public_der(key.public_key()):
        raise SystemExit("U8CO_TLS_KEY_FILE 与 U8CO_TLS_CERT_FILE 的证书不匹配")
    refuse_expired(leaf, "U8CO_TLS_CERT_FILE")
    _refuse_unloadable(cert_file, key_file, password)
    return TlsSettings(cert_file, key_file, leaf.not_valid_after_utc, password)


def refuse_expired(leaf: x509.Certificate, what: str) -> None:
    if leaf.not_valid_after_utc <= datetime.now(timezone.utc):
        raise SystemExit(f"{what} 的证书已过期（到期时间 {utc_text(leaf.not_valid_after_utc)}）")


def verify_pem_pair(cert_pem: bytes, key_pem: bytes, what: str = "HTTPS 证书") -> datetime:
    """校验 PEM 证书和未加密 PEM 私钥是否有效、匹配且未过期，返回到期时间。"""
    try:
        certs = x509.load_pem_x509_certificates(cert_pem)
    except ValueError:
        raise SystemExit(f"无法解析 {what}（非有效 PEM 证书）") from None
    if not certs:
        raise SystemExit(f"{what} 内容为空")
    leaf = certs[0]
    try:
        key = serialization.load_pem_private_key(key_pem, None)
    except TypeError:
        raise SystemExit("私钥受口令保护：请先解密，或改用 --tls-pfx 与 --tls-pfx-password-file") from None
    except ValueError:
        raise SystemExit("无法解析私钥（非有效 PEM 私钥）") from None
    if _public_der(leaf.public_key()) != _public_der(key.public_key()):
        raise SystemExit("私钥与证书不匹配")
    refuse_expired(leaf, what)
    return leaf.not_valid_after_utc


def _password(path: str) -> str:
    if not path:
        return ""
    value, problem = read_password_file(path)
    if problem:
        raise SystemExit(f"U8CO_TLS_KEY_PASSWORD_FILE {problem}")
    return value


def _leaf(path: str) -> x509.Certificate:
    try:
        with open(path, "rb") as handle:
            return x509.load_pem_x509_certificates(handle.read(_PEM_LIMIT))[0]
    except (OSError, ValueError):
        raise SystemExit("无法读取 U8CO_TLS_CERT_FILE 或内容非 PEM 证书") from None


def _private_key(path: str, password: str):
    try:
        with open(path, "rb") as handle:
            if not private_enough(path, handle.fileno()):
                raise SystemExit("U8CO_TLS_KEY_FILE 对属组或其他账户开放（应只给运行账户）")
            data = handle.read(_PEM_LIMIT)
    except OSError:
        raise SystemExit("无法读取 U8CO_TLS_KEY_FILE") from None
    try:
        return serialization.load_pem_private_key(data, password.encode("utf-8") or None)
    except (ValueError, TypeError):
        raise SystemExit("U8CO_TLS_KEY_FILE 读不出私钥（不是 PEM 私钥，或口令缺失、错误、多余）") from None


def _public_der(key) -> bytes:
    return key.public_bytes(serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo)


def _refuse_unloadable(cert_file: str, key_file: str, password: str) -> None:
    # 按服务实际的加载方式试一次；总是给口令参数，避免 OpenSSL 在终端上询问。
    try:
        ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(cert_file, key_file, password)
    except (OSError, ValueError) as exc:
        raise SystemExit(f"U8CO_TLS_CERT_FILE 和 U8CO_TLS_KEY_FILE 无法用于 HTTPS: {type(exc).__name__}") from None
