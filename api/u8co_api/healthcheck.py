"""健康检查：python -m u8co_api.healthcheck。直连监听地址，不走代理；配了 U8CO_TLS_CERT_FILE 时走 HTTPS。

应答原样写到标准输出，管理工具据此显示与桥的连接状态。
"""

from __future__ import annotations

import os
import ssl
import sys
import urllib.request

_BODY_LIMIT = 65536


def main() -> int:
    port = os.environ.get("U8CO_API_PORT", "").strip() or "8080"
    scheme, handlers = "http", [urllib.request.ProxyHandler({})]
    if os.environ.get("U8CO_TLS_CERT_FILE", "").strip():
        scheme = "https"
        handlers.append(urllib.request.HTTPSHandler(context=_loopback_context()))
    opener = urllib.request.build_opener(*handlers)
    try:
        with opener.open(f"{scheme}://{_probe_host()}:{port}/healthz", timeout=4) as response:
            print(response.read(_BODY_LIMIT).decode("ascii", "backslashreplace"))
            return 0 if response.status == 200 else 1
    except Exception:
        return 1


def _probe_host() -> str:
    # 监听全部地址时连回环；只监听某一个地址时回环上没有服务，连那个地址。
    host = os.environ.get("U8CO_API_HOST", "").strip()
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
