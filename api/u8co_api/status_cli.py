"""命令 u8co-api status：在服务容器或本机环境内探测 /healthz，输出版本、地址与连接状态。

退出码：0 已配置且健康；1 未配置或健康检查未通过；2 参数无效。
"""

from __future__ import annotations

import argparse
import json
import os
import urllib.error
from collections.abc import Mapping
from dataclasses import dataclass

from u8co_api import healthcheck

_BRIDGE_TEXT = {
    "ok": "正常",
    "pending": "正在检查",
    "refused": "已拒绝（请核对允许名单、连接密钥或系统时间）",
    "unhealthy": "异常（503）",
    "unreachable": "无法连接",
}


@dataclass(frozen=True)
class Status:
    ok: bool
    version: str
    url: str
    configured: bool
    bridge: str | None
    healthz: dict | None
    error: dict[str, str] | None


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="u8co-api status", description="查看 API 服务运行状态", allow_abbrev=False)
    parser.add_argument("--json", action="store_true", help="以 JSON 格式输出")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    return run(os.environ, as_json=args.json)


def run(env: Mapping[str, str], *, as_json: bool = False) -> int:
    status_code, body, reason = _probe_healthz(env)
    configured = isinstance(body, dict) and body.get("configured") is True
    healthy = status_code == 200 and isinstance(body, dict) and body.get("ok") is True and configured
    raw_bridge = body.get("bridge") if isinstance(body, dict) else None
    state = Status(
        ok=healthy,
        version=_version(env, body),
        url=_display_url(env),
        configured=configured,
        bridge=raw_bridge if isinstance(raw_bridge, str) else None,
        healthz=body,
        error=_error_of(healthy, status_code, configured, reason),
    )
    if as_json:
        _print_json(state)
    else:
        _print_text(state)
    return 0 if state.ok else 1


def _version(env: Mapping[str, str], body: dict | None) -> str:
    if isinstance(body, dict) and body.get("version"):
        return str(body["version"])
    return env.get("U8CO_VERSION", "").strip()


def _error_of(healthy: bool, status_code: int | None, configured: bool, reason: str) -> dict[str, str] | None:
    if healthy:
        return None
    if status_code == 200 and not configured:
        return {"code": "unconfigured", "message": "API 服务尚未完成配置"}
    return {"code": "unhealthy", "message": reason or "健康检查未通过"}


def _print_json(state: Status) -> None:
    payload: dict[str, object] = {
        "ok": state.ok,
        "version": state.version,
        "url": state.url,
        "configured": state.configured,
        "bridge": state.bridge,
    }
    if state.healthz is not None:
        payload["healthz"] = state.healthz
    if state.error is not None:
        payload["error"] = state.error
    print(json.dumps(payload, ensure_ascii=False))


def _print_text(state: Status) -> None:
    if state.version:
        print(f"版本：{state.version}")
    print(f"接口地址：{state.url}")
    if state.ok:
        print("服务状态：正常")
    elif state.error is not None:
        print(f"服务状态：异常（{state.error['message']}）")
    else:
        print("服务状态：异常")
    if state.bridge is not None:
        print(f"U8 连接服务：{_BRIDGE_TEXT.get(state.bridge, state.bridge)}")


def _display_url(env: Mapping[str, str]) -> str:
    scheme = healthcheck.scheme(env)
    publish = env.get("U8CO_PUBLISH", "").strip()
    if publish:
        return f"{scheme}://{publish}"
    host = env.get("U8CO_API_HOST", "").strip() or "127.0.0.1"
    port = env.get("U8CO_API_PORT", "").strip() or "8080"
    shown = f"[{host}]" if ":" in host and not host.startswith("[") else host
    return f"{scheme}://{shown}:{port}"


def _probe_healthz(env: Mapping[str, str]) -> tuple[int | None, dict | None, str]:
    try:
        status, raw = healthcheck.fetch(env)
    except urllib.error.HTTPError as exc:
        return exc.code, None, f"健康检查返回 HTTP {exc.code}"
    except Exception as exc:
        return None, None, f"无法连接本地接口（{type(exc).__name__}）"
    return status, _decode_json(raw), ""


def _decode_json(raw: bytes) -> dict | None:
    try:
        doc = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        return None
    return doc if isinstance(doc, dict) else None
