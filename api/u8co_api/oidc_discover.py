"""u8co-api oidc discover：读取身份提供方的发现文档和签名公钥，说明能不能用。

HTTP 访问、跳转限制和响应上限与服务取公钥时相同（jwks）。
"""

from __future__ import annotations

import http.client
import ssl
import urllib.error

from u8co_api import jwks
from u8co_api.errors import ApiError
from u8co_api.file_store import StoreError
from u8co_api.trust import ALGORITHMS


def discover(issuer: str, allow_insecure_http: bool = False) -> dict:
    """返回命令结果。失败抛 StoreError：unreachable、tls_untrusted、not_provider、issuer_mismatch、invalid。"""
    if not (issuer.startswith("https://") and jwks.url_allowed(issuer)):
        raise StoreError("发行者必须是 https URL", field="issuer")
    document = _fetch(issuer.rstrip("/") + "/.well-known/openid-configuration", "发现文档")
    found, keys_url = document.get("issuer"), document.get("jwks_uri")
    if not isinstance(found, str) or not isinstance(keys_url, str):
        raise _not_provider("发现文档缺少 issuer 或 jwks_uri")
    if not jwks.same_issuer(found, issuer):
        message = f"issuer 不一致：发现文档里是 {found}"
        raise StoreError(message, "issuer_mismatch", "issuer", {"found": found})
    if not jwks.url_allowed(keys_url, allow_insecure_http):
        raise _not_provider("发现文档里的 jwks_uri 不是 https 地址")
    keys = _keys(keys_url)
    endpoint = document.get("token_endpoint")
    provider = {
        "issuer": found,
        "jwks_uri": keys_url,
        "token_endpoint": endpoint if isinstance(endpoint, str) else "",
        "algorithms": _algorithms(keys, document),
        "key_count": len(keys),
    }
    out = {"ok": True, "provider": provider}
    if found != issuer:
        out["warning"] = f"发现文档里的 issuer 写作 {found}，与输入只差末尾的 /；信任项要按发现文档的写法填"
    return out


def _fetch(url: str, what: str) -> dict:
    try:
        return jwks.fetch_json(url)
    except ApiError as exc:
        code, reason = explain(exc)
        raise StoreError(f"{_TITLES[code]}（{what}）：{reason}", code) from None


def _keys(url: str) -> dict:
    try:
        found = jwks.index_jwks(_fetch(url, "签名公钥"))
    except ApiError:
        raise _not_provider("签名公钥的格式无效") from None
    if not found:
        raise _not_provider("没有可用的非对称签名公钥（提供方没有配置签名密钥时常见）")
    return found


def _algorithms(keys: dict, document: dict) -> list[str]:
    # 公钥写了 alg 时以公钥为准，否则取发现文档公布的算法。
    found = {key.alg for key in keys.values() if key.alg}
    advertised = document.get("id_token_signing_alg_values_supported")
    if not found and isinstance(advertised, list):
        found = {item for item in advertised if isinstance(item, str)}
    return sorted(found.intersection(ALGORITHMS))


_TITLES = {"unreachable": "不能连接", "tls_untrusted": "证书不受信任", "not_provider": "地址不是 OIDC 提供方"}


def _not_provider(reason: str) -> StoreError:
    return StoreError(f"{_TITLES['not_provider']}：{reason}", "not_provider", "issuer")


def explain(error: ApiError) -> tuple[str, str]:
    """jwks.fetch_json 的错误属于哪一类：（错误码, 原因）。"""
    cause = error.__cause__
    if isinstance(cause, urllib.error.HTTPError):
        return "not_provider", f"HTTP {cause.code}"
    if isinstance(cause, urllib.error.URLError):
        cause = cause.reason
    if isinstance(cause, ssl.SSLCertVerificationError):
        return "tls_untrusted", getattr(cause, "verify_message", "") or "证书校验失败"
    if isinstance(cause, TimeoutError):
        return "unreachable", "超时"
    if isinstance(cause, ssl.SSLError):
        return "unreachable", f"TLS 握手失败: {getattr(cause, 'reason', None) or cause}"
    if isinstance(cause, OSError | str):
        return "unreachable", str(getattr(cause, "strerror", None) or cause or type(cause).__name__)
    if isinstance(cause, http.client.HTTPException):
        return "not_provider", "响应不是 HTTP"
    return "not_provider", "响应超过 256 KiB 或不是 JSON 对象"
