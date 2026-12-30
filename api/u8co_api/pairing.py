"""授权码客户端：从授权码解出地址和一次性密钥，向 U8 应用服务器提交证明，取回并解密连接文档。

授权码 = Crockford base32（kind | 端口 | 主机 | 10 字节密钥 | 3 字节校验）。
协议：POST http://<主机>:<端口>/u8co-pair/v1/claim，不走代理，不跟随重定向。
返回的 Connection 使用授权码中的地址作为 bridge_url，不采信文档内的地址。
"""

from __future__ import annotations

import hashlib
import hmac
import http.client
import ipaddress
import json
import re
from dataclasses import replace

from u8co_api import connect_file
from u8co_api.bridge_state import CLOCK_LIMIT, clock_refused_text, skew_of

CLAIM_PATH = "/u8co-pair/v1/claim"
PROTOCOL_VERSION = 1
ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
CODE_LENGTH = 16
KDF_SALT = b"u8co-pair/v1"
KDF_ITERATIONS = 600_000
PROOF_MESSAGE = b"u8co-pair/claim"
MAX_RESPONSE_BYTES = 65536
DEFAULT_TIMEOUT = 30.0
CHECK_SALT = b"u8co-auth/v1"
CHECK_BYTES = 3
SECRET_BYTES = 10
# kind 1 = IPv4，2 = IPv6，3 = 主机名。
KIND_IPV4, KIND_IPV6, KIND_NAME = 1, 2, 3
EXPIRED_TEXT = "授权码已失效：请在 U8 应用服务器上生成新的授权码"

_VALUES = {ch: index for index, ch in enumerate(ALPHABET)}
_DROP_CHARS = re.compile(r"[\s-]+")
_TRANSLATE = str.maketrans({"O": "0", "I": "1", "L": "1"})
_HOST_NAME = re.compile(r"[A-Za-z0-9._-]{1,253}")
# kind + 端口 + 至少 1 字节主机 + 密钥 + 校验。
_MIN_BYTES = 1 + 2 + 1 + SECRET_BYTES + CHECK_BYTES
_TYPO = "授权码有误：请核对后重新输入"
_UNKNOWN = "授权码无法识别：请在 U8 应用服务器上生成新的授权码，并确认本机程序为最新版本"


class PairingError(ValueError):
    """取回连接信息失败。说明用中文写明原因与处理方式，不含授权码或密钥。"""


def _clean(raw: str) -> str:
    return _DROP_CHARS.sub("", raw.upper()).translate(_TRANSLATE)


def base32(data: bytes) -> str:
    """Crockford base32，高位在前，末字符不足 5 位时补 0。"""
    bits = len(data) * 8
    count = (bits + 4) // 5
    value = int.from_bytes(data, "big") << (count * 5 - bits)
    return "".join(ALPHABET[(value >> (5 * (count - 1 - i))) & 31] for i in range(count))


def _from_base32(text: str) -> bytes:
    size = len(text) * 5 // 8
    spare = len(text) * 5 - size * 8
    if spare >= 5 or any(ch not in _VALUES for ch in text):
        raise PairingError(_TYPO)
    value = 0
    for ch in text:
        value = value * 32 + _VALUES[ch]
    if value & ((1 << spare) - 1):
        raise PairingError(_TYPO)
    return (value >> spare).to_bytes(size, "big")


def check_bytes(body: bytes) -> bytes:
    """授权码的校验：SHA-256("u8co-auth/v1" + 前面各字节) 的前 3 字节。"""
    return hashlib.sha256(CHECK_SALT + body).digest()[:CHECK_BYTES]


def decode_auth_code(text: str) -> tuple[str, int, str]:
    """授权码 → (主机, 端口, 16 位一次性密钥)。输错的字符在发出请求前即被校验发现。"""
    raw = _from_base32(_clean(text))
    if len(raw) < _MIN_BYTES:
        raise PairingError(_TYPO)
    body, check = raw[:-CHECK_BYTES], raw[-CHECK_BYTES:]
    if not hmac.compare_digest(check_bytes(body), check):
        raise PairingError(_TYPO)
    port = int.from_bytes(body[1:3], "big")
    host = _host(body[0], body[3:-SECRET_BYTES])
    if port == 0:
        raise PairingError(_UNKNOWN)
    return host, port, base32(body[-SECRET_BYTES:])


def _host(kind: int, data: bytes) -> str:
    if kind == KIND_IPV4 and len(data) == 4:
        return str(ipaddress.IPv4Address(data))
    if kind == KIND_IPV6 and len(data) == 16:
        return str(ipaddress.IPv6Address(data))
    if kind == KIND_NAME and _HOST_NAME.fullmatch(data.decode("latin-1")):
        return data.decode("ascii")
    raise PairingError(_UNKNOWN)


def normalize_code(raw: str) -> str:
    """规范化 16 位一次性密钥：转大写、去除连字符和空白、O->0、I/L->1。"""
    cleaned = _clean(raw)
    if len(cleaned) != CODE_LENGTH or any(ch not in _VALUES for ch in cleaned):
        raise PairingError("一次性密钥格式无效：应为 16 位字符")
    return cleaned


def claim_proof(code: str, iterations: int = KDF_ITERATIONS) -> str:
    """计算证明：PBKDF2-HMAC-SHA256 派生密钥后再计算 HMAC-SHA256，返回 64 位小写十六进制。"""
    normalized = normalize_code(code)
    key = hashlib.pbkdf2_hmac("sha256", normalized.encode("ascii"), KDF_SALT, iterations, 32)
    return hmac.new(key, PROOF_MESSAGE, hashlib.sha256).hexdigest()


def format_host(host: str) -> str:
    return f"[{host}]" if ":" in host else host


def claim(auth_code: str, timeout: float = DEFAULT_TIMEOUT) -> connect_file.Connection:
    """用授权码取回并解密连接文档；bridge_url 固定为授权码中的地址。"""
    host, port, code = decode_auth_code(auth_code)
    body = {"version": PROTOCOL_VERSION, "proof": claim_proof(code)}
    payload = json.dumps(body, separators=(",", ":")).encode("ascii")
    status, date, raw = _post_claim(host, port, payload, timeout)
    if status != 200:
        raise _http_error(status, raw)
    skew = skew_of(date)
    if skew is not None and abs(skew) > CLOCK_LIMIT:
        raise PairingError(clock_refused_text(skew))
    if len(raw) > MAX_RESPONSE_BYTES:
        raise PairingError("U8 应用服务器返回的数据超过 64 KiB，无法使用：请生成新的授权码后重试")
    try:
        connection = connect_file.loads(raw, code)
    except connect_file.ConnectFileError:
        raise PairingError("U8 应用服务器返回的连接信息无法解析或校验失败：请生成新的授权码后重试") from None
    return replace(connection, bridge_url=f"http://{format_host(host)}:{port}/u8co")


def _post_claim(host: str, port: int, payload: bytes, timeout: float) -> tuple[int, str, bytes]:
    conn = http.client.HTTPConnection(host, port, timeout=timeout)
    try:
        conn.request(
            "POST",
            CLAIM_PATH,
            body=payload,
            headers={"Content-Type": "application/json", "Connection": "close"},
        )
        response = conn.getresponse()
        return response.status, response.getheader("Date") or "", response.read(MAX_RESPONSE_BYTES + 1)
    except (OSError, http.client.HTTPException) as exc:
        target = f"{format_host(host)}:{port}"
        raise PairingError(f"无法连接 U8 应用服务器 {target}（{type(exc).__name__}）：请检查网络和防火墙，并核对生成授权码时填写的 Linux 主机地址") from None
    finally:
        conn.close()


def _error_of(raw: bytes) -> dict:
    try:
        data = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, ValueError, RecursionError):
        return {}
    err = data.get("error") if isinstance(data, dict) else None
    return err if isinstance(err, dict) else {}


def _wrong_address(seen: object) -> str:
    text = "U8 应用服务器上填写的 Linux 主机地址与本机地址不一致"
    try:
        shown = str(ipaddress.ip_address(seen)) if isinstance(seen, str) else ""
    except ValueError:
        shown = ""
    if shown:
        return f"{text}：U8 应用服务器识别到的本机地址为 {shown}，请按此地址重新生成授权码"
    return f"{text}：请在 U8 应用服务器上核对本机地址后重新生成授权码"


def _http_error(status: int, raw: bytes) -> PairingError:
    if status == 404:
        return PairingError(EXPIRED_TEXT)
    err = _error_of(raw)
    code = str(err.get("code"))
    if code == "wrong_address":
        return PairingError(_wrong_address(err.get("address")))
    messages = {
        "wrong_code": "授权码已被新的授权码取代：请输入 U8 应用服务器上当前显示的授权码",
        "invalid": "U8 应用服务器拒绝了请求（HTTP 400）：请确认本机程序与 U8 应用服务器上的程序版本一致",
    }
    if code in messages:
        return PairingError(messages[code])
    if status == 403:
        return PairingError("U8 应用服务器拒绝了请求（HTTP 403）：请核对授权码后重试")
    return PairingError(f"U8 应用服务器返回异常应答（HTTP {status}）：请生成新的授权码后重试")
