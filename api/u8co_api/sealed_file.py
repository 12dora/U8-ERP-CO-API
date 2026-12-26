"""口令保护的 JSON 容器：连接文件（connect_file）和配置备份（backup_file）共用。

PBKDF2-HMAC-SHA256 派生密钥，AES-256-CBC 加密，HMAC-SHA256 校验（.NET Framework 都有）。
外层 format 同时是派生密钥和校验文本的标签，一种文件不能当另一种打开。
Windows 侧是 api/windows/ConnectionFile.ps1，两边共用 api/tests/connection_vectors.json 核对。
"""

from __future__ import annotations

import base64
import binascii
import hashlib
import hmac
from dataclasses import dataclass

from cryptography.hazmat.primitives import padding
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

VERSION = 1
ITERATIONS = 600_000
_ITERATION_RANGE = (100_000, 10_000_000)
_KDF, _CIPHER, _MAC = "pbkdf2-sha256", "aes-256-cbc", "hmac-sha256"


@dataclass(frozen=True)
class Kind:
    format: str
    # 出错说明里的称呼。
    noun: str
    error: type[ValueError]


def seal(kind: Kind, plain: bytes, password: str, salt_iv: tuple[bytes, bytes], iterations: int = ITERATIONS) -> dict:
    """加密后的外层文档。salt、iv 各 16 字节，每个文件随机取。"""
    salt, iv = salt_iv
    enc_key, mac_key = _keys(kind, password, salt, iterations)
    padder = padding.PKCS7(128).padder()
    encryptor = Cipher(algorithms.AES(enc_key), modes.CBC(iv)).encryptor()
    data = encryptor.update(padder.update(plain) + padder.finalize()) + encryptor.finalize()
    header = {
        "kdf": _KDF,
        "iterations": iterations,
        "salt": b64(salt),
        "cipher": _CIPHER,
        "mac": _MAC,
        "iv": b64(iv),
    }
    document = {"format": kind.format, "version": VERSION, "encryption": header, "data": b64(data)}
    document["tag"] = b64(_tag(kind, mac_key, header, document["data"]))
    return document


def open_sealed(kind: Kind, document: dict, password: str) -> bytes:
    """核对校验值后解密，返回明文文档的字节。"""
    header = _header(kind, document.get("encryption"))
    salt, iv = from_b64(kind, header.get("salt"), 16), from_b64(kind, header.get("iv"), 16)
    enc_key, mac_key = _keys(kind, password, salt, header["iterations"])
    body = document.get("data")
    data, tag = from_b64(kind, body), from_b64(kind, document.get("tag"), 32)
    if not hmac.compare_digest(_tag(kind, mac_key, header, body), tag):
        raise kind.error(f"口令不正确，或{kind.noun}已被篡改")
    decryptor = Cipher(algorithms.AES(enc_key), modes.CBC(iv)).decryptor()
    unpadder = padding.PKCS7(128).unpadder()
    try:
        padded = decryptor.update(data) + decryptor.finalize()
        return unpadder.update(padded) + unpadder.finalize()
    except ValueError:
        raise kind.error(f"{kind.noun}内容不完整") from None


def b64(data: bytes) -> str:
    return base64.b64encode(data).decode("ascii")


def from_b64(kind: Kind, value: object, length: int = 0) -> bytes:
    """非空的 base64 文本；length 非 0 时还要求解出的长度相同。"""
    try:
        found = base64.b64decode(value.encode("ascii"), validate=True) if isinstance(value, str) else b""
    except (binascii.Error, UnicodeEncodeError):
        found = b""
    if not found or (length and len(found) != length):
        raise kind.error(f"{kind.noun}内容不完整")
    return found


def _keys(kind: Kind, password: str, salt: bytes, iterations: int) -> tuple[bytes, bytes]:
    master = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, iterations, 32)
    return tuple(hmac.new(master, f"{kind.format}/{use}".encode(), hashlib.sha256).digest() for use in ("enc", "mac"))


def _tag(kind: Kind, mac_key: bytes, header: dict, data: str) -> bytes:
    parts = (kind.format, VERSION, header["kdf"], header["iterations"], header["salt"], header["cipher"])
    text = "\n".join(str(part) for part in (*parts, header["mac"], header["iv"], data))
    return hmac.new(mac_key, text.encode("ascii"), hashlib.sha256).digest()


def _header(kind: Kind, value: object) -> dict:
    if not isinstance(value, dict):
        raise kind.error("encryption 必须是对象")
    if (value.get("kdf"), value.get("cipher"), value.get("mac")) != (_KDF, _CIPHER, _MAC):
        raise kind.error("无法识别的加密方式，请升级本程序")
    iterations = value.get("iterations")
    low, high = _ITERATION_RANGE
    if type(iterations) is not int or not low <= iterations <= high:
        raise kind.error(f"iterations 必须是 {low} 到 {high} 的整数")
    return value
