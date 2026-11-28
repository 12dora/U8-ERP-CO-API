"""命令行：stats usage、stats candidates，查 u8co-api 的调用统计。由 u8co_cli_assist 并入。

和其它命令不同，这两条调的是 API 服务（GET /v1/co/stats/*，Bearer 令牌），不连桥，不要账套和 U8 口令。
地址：--api-url > 环境变量 U8CO_API_URL。
令牌：--token-file > 环境变量 U8CO_API_TOKEN_FILE（文件权限 600）> 环境变量 U8CO_API_TOKEN。令牌不能写进参数。
令牌要来自信任项写了 stats: true 的调用方。

stats usage [--from 2026-09-01] [--to 2026-09-30] [--group-by report] [--endpoint co:vouchers/load] [--report <报表 id>]
stats candidates [--days 30] [--min-daily-calls 20] [--min-p95-ms 2000]
"""

from __future__ import annotations

import argparse
import http.client
import ipaddress
import json
import os
import re
import urllib.parse
from pathlib import Path
from typing import Any

from co.client.u8co_errors import U8CoError
from co.client.u8co_settings import read_secret_file

GROUPS = ("endpoint", "report", "caller", "account")
_TOKEN = re.compile(r"[\x21-\x7e]+\Z")
_LIMIT = 8 * 1024 * 1024
_TIMEOUT = 60
_URL_ERROR = "API 地址必须是 http(s)://主机[:端口][/前缀]"
# 子命令 → (路由, 查询参数名与 argparse 属性名)
_QUERIES = {
    "usage": (
        "/v1/co/stats/usage",
        (("from", "start"), ("to", "end"), ("group_by", "group_by"), ("endpoint", "endpoint"), ("report", "report")),
    ),
    "candidates": (
        "/v1/co/stats/candidates",
        (("days", "days"), ("min_daily_calls", "min_daily_calls"), ("min_p95_ms", "min_p95_ms")),
    ),
}


def add_commands(sub: Any) -> None:
    stats = sub.add_parser("stats", help="u8co-api 的调用统计", allow_abbrev=False)
    inner = stats.add_subparsers(dest="stats_command", required=True)
    usage = _command(inner, "usage")
    usage.add_argument("--from", dest="start", help="起始时间（UTC）：yyyy-MM-dd 或 yyyy-MM-ddTHH")
    usage.add_argument("--to", dest="end", help="结束时间（UTC），含该日 / 该小时")
    usage.add_argument("--group-by", choices=GROUPS)
    usage.add_argument("--endpoint", help="只看一个接口，例如 co:vouchers/load")
    usage.add_argument("--report", help="只看一张通用报表（报表 id）")
    candidates = _command(inner, "candidates")
    candidates.add_argument("--days", type=int)
    candidates.add_argument("--min-daily-calls", type=float)
    candidates.add_argument("--min-p95-ms", type=int)


def _command(inner: Any, name: str) -> argparse.ArgumentParser:
    # 不收缩写：否则 --token <令牌> 会被当成 --token-file，把令牌当路径打印出来。
    cmd = inner.add_parser(name, allow_abbrev=False)
    cmd.add_argument("--api-url", help="API 服务地址，例如 https://u8co.example.com；缺省取 U8CO_API_URL")
    cmd.add_argument("--token-file", help="访问令牌文件；缺省取 U8CO_API_TOKEN_FILE 或 U8CO_API_TOKEN")
    return cmd


def run_stats(parsed: argparse.Namespace) -> dict[str, Any]:
    route, names = _QUERIES[parsed.stats_command]
    params = {key: getattr(parsed, attr) for key, attr in names if getattr(parsed, attr) is not None}
    base = _api_url(parsed.api_url)
    return fetch(base, _token(parsed.token_file), route + ("?" + urllib.parse.urlencode(params) if params else ""))


def _api_url(given: str | None) -> urllib.parse.SplitResult:
    value = given or os.environ.get("U8CO_API_URL", "").strip()
    if not value:
        raise SystemExit("没有 API 地址：用 --api-url 或环境变量 U8CO_API_URL 指定")
    parts = _split(value.rstrip("/"))
    if parts is None:
        raise SystemExit(_URL_ERROR)
    if parts.scheme == "http" and not _loopback(parts.hostname):
        raise SystemExit("API 地址必须用 https（只有本机回环地址可以用 http）")
    return parts


def _split(value: str) -> urllib.parse.SplitResult | None:
    """拆分 API 地址；写法或端口不合法、带账号口令、查询串或片段时返回 None。"""
    try:
        parts = urllib.parse.urlsplit(value)
        port = parts.port
    except ValueError:
        return None
    # 账号、口令可能是空串（https://:口令@主机），要和 None 比。
    if parts.username is not None or parts.password is not None or parts.query or parts.fragment or port == 0:
        return None
    if parts.scheme not in ("http", "https") or not parts.hostname:
        return None
    return parts


def _loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _token(token_file: str | None) -> str:
    name = token_file or os.environ.get("U8CO_API_TOKEN_FILE", "").strip()
    if name:
        value = read_secret_file(Path(name).expanduser(), "访问令牌文件")
    else:
        value = os.environ.get("U8CO_API_TOKEN", "").strip()
    if not value:
        raise SystemExit("没有访问令牌：用 --token-file、环境变量 U8CO_API_TOKEN_FILE 或 U8CO_API_TOKEN 提供")
    if _TOKEN.fullmatch(value) is None:
        raise SystemExit("访问令牌不能含空白或非 ASCII 字符")
    return value


def fetch(base: urllib.parse.SplitResult, token: str, target: str) -> dict[str, Any]:
    # http.client 不走 http_proxy，也不跟随重定向：令牌只发给给定的地址。
    kind = http.client.HTTPSConnection if base.scheme == "https" else http.client.HTTPConnection
    conn = kind(base.hostname, base.port, timeout=_TIMEOUT)
    try:
        conn.request("GET", base.path + target, headers={"Authorization": f"Bearer {token}"})
        response = conn.getresponse()
        status, raw = response.status, response.read(_LIMIT + 1)
    except (http.client.HTTPException, TimeoutError, OSError) as exc:
        raise U8CoError(0, "connect_failed", "连不上 u8co-api") from exc
    finally:
        conn.close()
    return _parse(status, raw)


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
