"""桥协议的服务端一侧：验签、随机数、口令解密。密钥派生和签名沿用客户端的实现。"""

from __future__ import annotations

import base64
import binascii
import hmac
import re
import threading
import time
from collections.abc import Callable, Mapping

from cryptography.hazmat.primitives import padding
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

from co.client.u8co_crypto import SignedRequest, derive_keys, sign
from co.simbridge.errors import SimError

CLOCK_SKEW = 120
NONCE_SECONDS = 600
_TS = re.compile(r"[0-9]{1,12}")
_NONCE = re.compile(r"[0-9a-f]{32}")


_HEADERS = ("X-U8co-Ts", "X-U8co-Nonce", "X-U8co-Sig")


def signed(headers: Mapping[str, str]) -> bool:
    return any(headers.get(name) for name in _HEADERS)


class Gate:
    def __init__(self, secret_hex: str, clock: Callable[[], float] = time.time) -> None:
        self._k_mac, self._k_enc = derive_keys(secret_hex)
        self._clock = clock
        self._seen: dict[str, float] = {}
        self._lock = threading.Lock()

    def authorize(self, method: str, path: str, headers: Mapping[str, str], body: bytes) -> None:
        """任何一项不符都是同一个 401，不说明原因。"""
        ts, nonce, given = (headers.get(name) or "" for name in _HEADERS)
        if not (_TS.fullmatch(ts) and _NONCE.fullmatch(nonce) and path.isascii() and given.isascii()):
            raise _denied()
        if abs(self._clock() - int(ts)) > CLOCK_SKEW:
            raise _denied()
        expected = sign(self._k_mac, SignedRequest(method, path, body, ts, nonce))
        if not hmac.compare_digest(expected, given) or not self._fresh(nonce):
            raise _denied()

    def password(self, sealed: object) -> str:
        try:
            raw = base64.b64decode(sealed if isinstance(sealed, str) else "", validate=True)
            decryptor = Cipher(algorithms.AES(self._k_enc), modes.CBC(raw[:16])).decryptor()
            padded = decryptor.update(raw[16:]) + decryptor.finalize()
            unpadder = padding.PKCS7(128).unpadder()
            return (unpadder.update(padded) + unpadder.finalize()).decode("utf-8")
        except (binascii.Error, ValueError) as exc:
            raise SimError(400, "bad_request", "password_enc 无法解密", "password_enc") from exc

    def _fresh(self, nonce: str) -> bool:
        now = self._clock()
        with self._lock:
            self._seen = {key: until for key, until in self._seen.items() if until > now}
            if nonce in self._seen:
                return False
            self._seen[nonce] = now + NONCE_SECONDS
        return True


def _denied() -> SimError:
    return SimError(401, "unauthorized", "未授权")
