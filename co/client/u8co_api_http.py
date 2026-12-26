"""调用 u8co-api HTTP 接口的公共原语（Bearer 令牌认证，不连桥、不走 http_proxy、不跟随重定向）。

供 stats 与 accounts 命令行共用：
地址：--api-url > 环境变量 U8CO_API_URL（仅本机回环允许 http，其余必须 https）。
令牌：--token-file > 环境变量 U8CO_API_TOKEN_FILE（权限 600）> 环境变量 U8CO_API_TOKEN。
"""

from __future__ import annotations

import argparse
import http.client
import ipaddress
import json
import os
import re
import urllib.parse
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from co.client.u8co_client import is_http_url
from co.client.u8co_errors import U8CoError, connect_failed_message
from co.client.u8co_settings import read_secret_file

_TOKEN = re.compile(r"[\x21-\x7e]+\Z")
_LIMIT = 8 * 1024 * 1024
_TIMEOUT = 60.0
_URL_ERROR = "API 地址必须是 http(s)://主机[:端口][/前缀]"


@dataclass(frozen=True)
class ApiEndpoint:
    base: urllib.parse.SplitResult
    token: str
    timeout: float = _TIMEOUT


def add_api_args(cmd: argparse.ArgumentParser) -> None:
    cmd.add_argument("--api-url", help="API 服务地址，例如 https://u8co.example.com；缺省取 U8CO_API_URL")
    cmd.add_argument("--token-file", help="访问令牌文件；缺省取 U8CO_API_TOKEN_FILE 或 U8CO_API_TOKEN")


def resolve_api_url(given: str | None) -> urllib.parse.SplitResult:
    value = given or os.environ.get("U8CO_API_URL", "").strip()
    if not value:
        raise SystemExit("未配置 API 地址：请通过 --api-url 或环境变量 U8CO_API_URL 指定")
    parts = _split(value.rstrip("/"))
    if parts is None:
        raise SystemExit(_URL_ERROR)
    if parts.scheme == "http" and not _loopback(parts.hostname or ""):
        raise SystemExit("API 地址必须用 https（只有本机回环地址可以用 http）")
    return parts


def resolve_api_token(token_file: str | None) -> str:
    name = token_file or os.environ.get("U8CO_API_TOKEN_FILE", "").strip()
    if name:
        value = read_secret_file(Path(name).expanduser(), "访问令牌文件")
    else:
        value = os.environ.get("U8CO_API_TOKEN", "").strip()
    if not value:
        raise SystemExit("未配置访问令牌：请通过 --token-file、环境变量 U8CO_API_TOKEN_FILE 或 U8CO_API_TOKEN 提供")
    if _TOKEN.fullmatch(value) is None:
        raise SystemExit("访问令牌不能含空白或非 ASCII 字符")
    return value


def api_request(
    ep: ApiEndpoint, method: str, target: str, payload: dict[str, Any] | None = None
) -> dict[str, Any]:
    # http.client 不走 http_proxy，也不跟随重定向：令牌只发给给定的 API 地址。
    body = None
    headers = {"Authorization": f"Bearer {ep.token}", "Accept": "application/json"}
    if payload is not None:
        body = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        headers["Content-Type"] = "application/json; charset=utf-8"
    kind = http.client.HTTPSConnection if ep.base.scheme == "https" else http.client.HTTPConnection
    conn = kind(ep.base.hostname or "", ep.base.port, timeout=ep.timeout)
    try:
        conn.request(method, ep.base.path + target, body=body, headers=headers)
        response = conn.getresponse()
        status, raw = response.status, response.read(_LIMIT + 1)
    except (http.client.HTTPException, TimeoutError, OSError) as exc:
        raise U8CoError(0, "connect_failed", connect_failed_message("u8co-api")) from exc
    finally:
        conn.close()
    return _parse(status, raw)


def _split(value: str) -> urllib.parse.SplitResult | None:
    """拆分 API 地址；写法或端口不合法、带账号口令、查询串或片段时返回 None。"""
    try:
        parts = urllib.parse.urlsplit(value)
        port = parts.port
    except ValueError:
        return None
    if parts.username is not None or parts.password is not None or parts.query or parts.fragment or port == 0:
        return None
    if not is_http_url(parts):
        return None
    return parts


def _loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _parse(status: int, raw: bytes) -> dict[str, Any]:
    try:
        body = json.loads(raw.decode("utf-8")) if len(raw) <= _LIMIT else None
    except (UnicodeDecodeError, json.JSONDecodeError):
        body = None
    if status == 200 and isinstance(body, dict):
        return body
    error = body.get("error") if isinstance(body, dict) else None
    if not isinstance(error, dict):
        raise U8CoError(status, "bad_response", f"u8co-api 返回 HTTP {status}，响应无法解析")
    code, message = str(error.get("code") or "error"), str(error.get("message") or "")
    raise U8CoError(status, code, message, str(error.get("field") or ""), str(error.get("hint") or ""))
