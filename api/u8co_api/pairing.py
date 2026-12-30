"""配对协议客户端：向 Windows 侧配对服务提交配对码证明，取回并解密连接文档。

协议：POST http://<host>:<port>/u8co-pair/v1/claim，不走代理，不跟随重定向。
返回的 Connection 使用实际连接的地址作为 bridge_url，不采信文档内的地址。
"""

from __future__ import annotations

import hashlib
import hmac
import http.client
import ipaddress
import json
import re
from dataclasses import replace
from urllib.parse import urlsplit

from u8co_api import connect_file
from u8co_api.bridge_state import CLOCK_LIMIT, clock_refused_text, skew_of

DEFAULT_PORT = 18089
CLAIM_PATH = "/u8co-pair/v1/claim"
PROTOCOL_VERSION = 1
ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
CODE_LENGTH = 16
KDF_SALT = b"u8co-pair/v1"
KDF_ITERATIONS = 600_000
PROOF_MESSAGE = b"u8co-pair/claim"
MAX_RESPONSE_BYTES = 65536
DEFAULT_TIMEOUT = 30.0

_ALPHABET_SET = frozenset(ALPHABET)
_DROP_CHARS = re.compile(r"[\s-]+")
_TRANSLATE = str.maketrans({"O": "0", "I": "1", "L": "1"})


class PairingError(ValueError):
    """配对失败。说明用中文写明原因与处理方式，不含配对码或密钥。"""


def normalize_code(raw: str) -> str:
    """规范化配对码：转大写、去除连字符和空白、O->0、I/L->1，并校验为 16 位有效字符。"""
    cleaned = _DROP_CHARS.sub("", raw.upper()).translate(_TRANSLATE)
    if len(cleaned) != CODE_LENGTH or not set(cleaned) <= _ALPHABET_SET:
        raise PairingError("配对码格式无效：应为 16 位字符（例如 XXXX-XXXX-XXXX-XXXX），请核对后重试")
    return cleaned


def claim_proof(code: str, iterations: int = KDF_ITERATIONS) -> str:
    """计算配对证明：PBKDF2-HMAC-SHA256 派生密钥后再计算 HMAC-SHA256，返回 64 位小写十六进制。"""
    normalized = normalize_code(code)
    key = hashlib.pbkdf2_hmac("sha256", normalized.encode("ascii"), KDF_SALT, iterations, 32)
    return hmac.new(key, PROOF_MESSAGE, hashlib.sha256).hexdigest()


def format_host(host: str) -> str:
    return f"[{host}]" if ":" in host else host


def parse_address(raw: str) -> tuple[str, int]:
    """解析配对地址 HOST[:PORT]，端口缺省 18089。"""
    text = raw.strip()
    if not text or "://" in text or any(ch in text for ch in "/?#@ \t\r\n"):
        raise PairingError("配对地址无效：应为 主机[:端口]（例如 192.0.2.10:18089）")
    try:
        addr = ipaddress.ip_address(text)
    except ValueError:
        addr = None
    if isinstance(addr, ipaddress.IPv6Address):
        return str(addr), DEFAULT_PORT
    return _split_host_port(text)


def _split_host_port(text: str) -> tuple[str, int]:
    try:
        parts = urlsplit("//" + text)
        host = parts.hostname or ""
        port = DEFAULT_PORT if parts.port is None else parts.port
    except ValueError:
        raise PairingError(f"配对地址无效：{text}，应为 主机[:端口]（例如 192.0.2.10:18089）") from None
    if not host or not host.isascii() or not 1 <= port <= 65535:
        raise PairingError(f"配对地址无效：{text}，应为 主机[:端口]（端口须在 1 到 65535 之间）")
    return host, port


def claim(address: str, code: str, timeout: float = DEFAULT_TIMEOUT) -> connect_file.Connection:
    """向配对服务提交证明并解密连接文档；bridge_url 固定为实际连接的地址。"""
    host, port = parse_address(address)
    normalized = normalize_code(code)
    payload = json.dumps({"version": PROTOCOL_VERSION, "proof": claim_proof(normalized)}, separators=(",", ":")).encode(
        "ascii"
    )
    status, date, raw = _post_claim(host, port, payload, timeout)
    if status != 200:
        raise _http_error(status, raw)
    skew = skew_of(date)
    if skew is not None and abs(skew) > CLOCK_LIMIT:
        raise PairingError(clock_refused_text(skew))
    if len(raw) > MAX_RESPONSE_BYTES:
        raise PairingError("配对服务返回的数据超过 64 KiB，无法使用：请核对配对地址")
    try:
        connection = connect_file.loads(raw, normalized)
    except connect_file.ConnectFileError:
        raise PairingError("配对服务返回的内容无法解析或校验失败：请确认配对地址正确并重新发起配对") from None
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
        raise PairingError(
            f"无法连接配对地址 {target}（{type(exc).__name__}）：请确认 U8 服务器已开启配对且网络可达"
        ) from None
    finally:
        conn.close()


def _error_code(raw: bytes) -> str:
    try:
        data = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        return ""
    err = data.get("error") if isinstance(data, dict) else None
    code = err.get("code") if isinstance(err, dict) else ""
    return code if isinstance(code, str) else ""


def _http_error(status: int, raw: bytes) -> PairingError:
    if status == 404:
        return PairingError("配对未开启或已结束（HTTP 404）：请在 U8 服务器重新生成安装命令")
    code = _error_code(raw)
    messages = {
        "wrong_code": "配对码不正确：请核对配对码后重试",
        "wrong_address": "本机地址与配对时填写的 Linux 主机地址不一致：请在 U8 服务器核对地址后重新发起配对",
        "invalid": "配对请求无效（HTTP 400）：请确认程序版本匹配后重试",
    }
    if code in messages:
        return PairingError(messages[code])
    if status == 403:
        return PairingError("配对服务拒绝了请求（HTTP 403）：请核对配对码与本机地址后重试")
    return PairingError(f"配对服务返回异常应答（HTTP {status}）：请核对配对地址并确认配对已开启")
