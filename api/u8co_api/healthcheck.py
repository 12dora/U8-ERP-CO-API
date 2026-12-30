"""健康检查：python -m u8co_api.healthcheck。直连监听地址，不走代理；配了 U8CO_TLS_CERT_FILE 时走 HTTPS。

应答原样写到标准输出，管理工具据此显示与桥的连接状态。
"""

from __future__ import annotations

import os
import ssl
import sys
import urllib.request
from collections.abc import Mapping

_BODY_LIMIT = 65536


def main() -> int:
    try:
        status, body = fetch(os.environ)
    except Exception:
        return 1
    print(body.decode("ascii", "backslashreplace"))
    return 0 if status == 200 else 1


def scheme(env: Mapping[str, str]) -> str:
    return "https" if env.get("U8CO_TLS_CERT_FILE", "").strip() else "http"


def fetch(env: Mapping[str, str]) -> tuple[int, bytes]:
    """按服务的监听设置请求 /healthz，返回状态码和应答；连接失败或非 2xx 时抛出 urllib 的异常。"""
    port = env.get("U8CO_API_PORT", "").strip() or "8080"
    handlers: list[urllib.request.BaseHandler] = [urllib.request.ProxyHandler({})]
    if scheme(env) == "https":
        handlers.append(urllib.request.HTTPSHandler(context=_loopback_context()))
    url = f"{scheme(env)}://{_probe_host(env)}:{port}/healthz"
    with urllib.request.build_opener(*handlers).open(url, timeout=4) as response:
        return response.status, response.read(_BODY_LIMIT)


def _probe_host(env: Mapping[str, str]) -> str:
    # 监听全部地址时连回环；只监听某一个地址时回环上没有服务，连那个地址。
    host = env.get("U8CO_API_HOST", "").strip()
    if host in ("", "0.0.0.0"):
        return "127.0.0.1"
    if host == "::":
        return "[::1]"
    return f"[{host}]" if ":" in host else host


def _loopback_context() -> ssl.SSLContext:
    # 只连本机探活：证书的名称对不上地址，有效性在启动时查、到期在响应里报，这里不校验。
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    return context


if __name__ == "__main__":
    sys.exit(main())
