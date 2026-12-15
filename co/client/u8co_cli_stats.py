"""命令行：stats usage、stats candidates，查 u8co-api 的调用统计。由 u8co_cli_assist 并入。

和其它命令不同，这两条调的是 API 服务（GET /v1/co/stats/*，Bearer 令牌），不连桥，不要账套和 U8 口令。
令牌要来自信任项写了 stats: true 的调用方。

stats usage [--from 2026-09-01] [--to 2026-09-30] [--group-by report] [--endpoint co:vouchers/load] [--report <报表 id>]
stats candidates [--days 30] [--min-daily-calls 20] [--min-p95-ms 2000]
"""

from __future__ import annotations

import argparse
import urllib.parse
from typing import Any

from co.client.u8co_api_http import ApiEndpoint, add_api_args, api_request, resolve_api_token, resolve_api_url

GROUPS = ("endpoint", "report", "caller", "account")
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
    add_api_args(cmd)
    return cmd


def run_stats(parsed: argparse.Namespace) -> dict[str, Any]:
    route, names = _QUERIES[parsed.stats_command]
    params = {key: getattr(parsed, attr) for key, attr in names if getattr(parsed, attr) is not None}
    ep = ApiEndpoint(resolve_api_url(parsed.api_url), resolve_api_token(parsed.token_file))
    return api_request(ep, "GET", route + ("?" + urllib.parse.urlencode(params) if params else ""))
