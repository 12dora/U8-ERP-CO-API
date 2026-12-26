"""工具失败的构造和结果封装：本地失败、接口错误、传输错误，以及调用参数的本地检查。

工具失败（HTTP 错误、网络错误、参数不对、配置问题）都是 isError 的工具结果，不是 JSON-RPC 错误。
错误结果：{"status": HTTP 状态（本地失败为 0）, "error": {"code", "message", "retryable", ...}}。
"""

from __future__ import annotations

import json

from u8co_mcp.http import Response
from u8co_mcp.tools import NO_LOGIN_FIELDS, get_query

RETRYABLE_STATUS = (429, 502, 503)
GATEWAY_STATUS = (502, 503, 504)
SELECTORS = ("route", "type", "archive", "gl")
CHECK_FIRST = "写入可能已生效：先用 u8_idempotency_get 或读取核对，不要直接重试"


class UnknownTool(Exception):
    """协议层按 -32602 回。"""


class ToolFailure(Exception):
    def __init__(self, payload: dict):
        super().__init__(payload.get("error", {}).get("code", "error"))
        self.payload = payload


def local_failure(code: str, message: str, retryable: bool = False, hint: str = "", field: str = "") -> ToolFailure:
    error = {"code": code, "message": message, "retryable": retryable}
    if field:
        error["field"] = field
    if hint:
        error["hint"] = hint
    return ToolFailure({"status": 0, "error": error})


def tool_result(obj: dict, is_error: bool = False) -> dict:
    text = json.dumps(obj, ensure_ascii=False, separators=(",", ":"))
    return {"content": [{"type": "text", "text": text}], "structuredContent": obj, "isError": is_error}


def api_error(resp: Response, data: object, write: bool = False) -> dict:
    error = data.get("error") if isinstance(data, dict) else None
    if isinstance(error, dict) and isinstance(error.get("code"), str):
        return error
    if write and resp.status in GATEWAY_STATUS:
        # 反向代理的错误页可能掩盖了已经完成的写入。
        return unknown_outcome(f"HTTP {resp.status}，响应不是接口的错误格式")
    retryable = resp.status in RETRYABLE_STATUS
    return {"code": "bad_response", "message": f"HTTP {resp.status}，响应不是接口的错误格式", "retryable": retryable}


def mgmt_unavailable() -> ToolFailure:
    return local_failure(
        "mgmt_forbidden",
        "无权查询经营管理数据：配置未启用 mgmt，或令牌无经营管理权限",
        hint="在 MCP 配置里加 mgmt 段，并让身份提供方给本客户端的令牌加上 mgmt.claim 声明或 mgmt.scope",
    )


def describe_selector(args: dict) -> str:
    """route / type / archive / gl 只能给一个；type=gl 等同 gl=true。op、source 只配合 type。"""
    if args.get("type") == "gl":
        args = dict(args, type=None, gl=True)
    given = [k for k in SELECTORS if args.get(k)]
    if len(given) > 1:
        raise local_failure("bad_arguments", "route、type、archive、gl 一次只给一个")
    extra = [k for k in ("op", "source") if args.get(k)]
    if extra and given != ["type"]:
        raise local_failure("bad_arguments", "op、source 仅可与 type 配合使用", field=extra[0])
    if (args.get("op") == "generate") != bool(args.get("source")):
        message = "source 仅可与 op=generate 配合使用，且 op=generate 必须提供 source"
        raise local_failure("bad_arguments", message, field="source")
    return given[0]


def unknown_outcome(message: str) -> dict:
    return {"code": "outcome_unknown", "message": message, "retryable": False, "hint": CHECK_FIRST}


def no_login_body(route: str, body: object) -> dict:
    """不登录路由的 body：只许 NO_LOGIN_FIELDS 里的字段和类型；账套、操作员、口令之类在本地拒绝，不会发出去。"""
    allowed = NO_LOGIN_FIELDS[route]
    given = {} if body is None else body
    if not isinstance(given, dict):
        raise local_failure("bad_arguments", f"{route} 的 body 必须是对象")
    bad = sorted(str(k) for k in given if k not in allowed)
    if bad:
        raise local_failure("bad_arguments", f"{route} 的 body 仅允许包含 {', '.join(allowed)}，不能包含 {', '.join(bad)}")
    for key, value in given.items():
        if type(value) is not allowed[key]:
            raise local_failure("bad_arguments", f"{route} 的 {key} 类型无效", field=key)
    return dict(given)


def dry_run_requested(args: dict, body: dict) -> bool:
    """参数 dry_run 和 body 里的 dry_run 等价（arap/writeoff/auto 的计划模式也走这里），都必须是 JSON 布尔值。
    取出 body 里的 dry_run；两处都给了但不一致时拒绝，免得把预演当成正式写入。"""
    arg = args.get("dry_run")
    if "dry_run" not in body:
        return arg is True
    value = body.pop("dry_run")
    if not isinstance(value, bool):
        raise local_failure("bad_arguments", "body.dry_run 必须是 true 或 false", field="body.dry_run")
    if arg is not None and arg != value:
        raise local_failure("bad_arguments", "dry_run 参数和 body.dry_run 不一致", field="body.dry_run")
    return value


def http_failure(resp: Response, error: dict) -> ToolFailure:
    payload: dict = {"status": resp.status, "error": error}
    retry_after = resp.headers.get("retry-after", "")
    if retry_after.isdigit():
        payload["retry_after"] = int(retry_after)
    return ToolFailure(payload)


def get_query_body(route: str, body: dict | None) -> dict:
    """GET 路由的查询参数；不收 body 的 GET 路由带了 body、或带了不认识的键，报 bad_arguments。"""

    try:
        query = get_query(route, body)
    except ValueError as exc:
        raise local_failure("bad_arguments", str(exc)) from None
    if query is None:
        raise local_failure("bad_arguments", f"{route} 是 GET，不带 body")
    return query
