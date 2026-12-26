"""身份绑定服务（person_proxy）客户端：incoming 方式下以调用者本人绑定的 U8 操作员执行经营管理查询和通用读取。

协议（每次工具调用一次请求）：
    POST {url}
    Authorization: Bearer <person_proxy.token_file 里的服务令牌>
    X-U8co-Caller-Token: <调用者本次请求的 Bearer 令牌，原样>
经营管理查询（单账套写 acc，多账套写 accs，全有或全无）：
    {"acc": "801" | "accs": ["801", "802"], "route": "reports/mgmt/pnl", "body": {...不含任何登录...}}
通用读取（单账套；route 是 /v1/co/ 之后的路由名；query 没有时不写，值都是字符串）：
    {"acc": "801", "route": "gl/vouchers/load", "body": {...不含任何登录...}, "query": {"fields": "...", "compact": "true"}}
响应：
    200 {"ok": true, "data": <API 的 JSON>}
    409 {"error": {"code": "binding_missing", "accs_missing": ["802"]?}}   调用者在账套没有绑定 U8 操作员
    403 {"error": {"code": "mgmt_forbidden" | "read_forbidden" | "no_permission"}}
    400 {"error": {"code": "forbidden_field"}}                               body 里带了登录相关的键
    API 报错时：API 的 HTTP 状态和 {"error": <API 的错误对象>}（通用读取按接口错误转述，只取规定的字段）

本服务从不发送 U8 口令，也不在日志里写两个令牌；调用者令牌由身份绑定服务（或 API）验签。
"""

from __future__ import annotations

import json
import re

from u8co_mcp.config import PersonProxyConfig
from u8co_mcp.http import UAP_RUN_PATH, UAP_RUN_TIMEOUT, USER_AGENT, Send, TransportError

CALLER_HEADER = "X-U8co-Caller-Token"
# 请求体里不允许出现的键（纵深防御：工具参数的 schema 已经不允许，这里再查一次）。
_LOGIN_KEYS = frozenset({"logins", "login", "acc", "accs", "operator", "password", "password_enc"})
_RETRYABLE = (429, 502, 503, 504)
_ACC = re.compile(r"^\d{3}\Z")
_CODE = re.compile(r"^[a-z][a-z0-9_]{0,63}\Z")
_MESSAGE_MAX = 500
_FIELD_MAX = 128
_MESSAGES = {
    "binding_missing": "当前用户在账套 {acc} 未绑定 U8 操作员，无法按 U8 权限查询经营数据",
    "mgmt_forbidden": "当前用户无账套 {acc} 的经营管理查询权限",
    "no_permission": "当前用户绑定的 U8 操作员在账套 {acc} 无此查询的功能权限",
}
_HINTS = {
    "binding_missing": "先在身份绑定服务中绑定当前用户在该账套的 U8 操作员，再查询",
    "mgmt_forbidden": "向管理员申请该账套的经营管理查询权限",
    "read_forbidden": "向管理员申请该账套的读取权限",
    "no_permission": "请 U8 管理员为对应操作员分配相应的查询功能权限",
}
# 通用读取的已知拒绝：(HTTP 状态, 错误码) → 消息
_READ_DENIED = {
    (409, "binding_missing"): "当前用户在账套 {acc} 未绑定 U8 操作员，无法按 U8 权限查询",
    (403, "read_forbidden"): "当前用户无账套 {acc} 的读取权限",
    (403, "no_permission"): _MESSAGES["no_permission"],
}
_FORBIDDEN_FIELD = "请求体不能包含账套、操作员、口令等登录字段：由身份绑定服务按当前用户的绑定注入"


class ProxyFailure(Exception):
    """payload 同工具错误结果：{"status", "error": {"code", "message", "retryable", ...}}。"""

    def __init__(self, payload: dict):
        super().__init__(payload["error"]["code"])
        self.payload = payload


def login_keys(body: dict) -> list[str]:
    """body 顶层里登录相关的键（不区分大小写）；身份绑定服务的请求体不能有。"""
    return sorted(str(k) for k in body if str(k).lower() in _LOGIN_KEYS)


def call(cfg: PersonProxyConfig, send: Send, tokens: tuple[str, str], request: tuple[list[str], str, dict]) -> dict:
    """经营管理查询。tokens：(服务令牌, 调用者令牌)；request：(账套列表, 路由名, 请求体)。成功返回 data（JSON 对象）。"""
    accs, route, body = request
    target = {"acc": accs[0]} if len(accs) == 1 else {"accs": list(accs)}
    status, payload = _post(cfg, send, tokens, dict(target, route=route, body=body))
    if status == 200:
        return _whole(_data(payload))
    raise _error(status, payload, accs)


def read(cfg: PersonProxyConfig, send: Send, tokens: tuple[str, str], request: tuple[str, str, dict, dict]) -> dict:
    """通用读取。request：(账套, 路由名, 请求体, 查询参数)。成功返回 API 的 JSON 对象。"""
    acc, route, body, query = request
    target = {"acc": acc, "route": route, "body": body}
    if query:
        target["query"] = {str(k): str(v) for k, v in query.items()}
    status, payload = _post(cfg, send, tokens, target)
    if status == 200:
        return _data(payload)
    raise _read_error(status, payload, acc)


def _post(cfg: PersonProxyConfig, send: Send, tokens: tuple[str, str], target: dict) -> tuple[int, object]:
    service_token, caller_token = tokens
    if login_keys(target["body"]):
        raise AssertionError("身份绑定服务的请求体不能带登录信息")
    headers = {
        "Accept": "application/json",
        "Content-Type": "application/json; charset=utf-8",
        "User-Agent": USER_AGENT,
        "Authorization": "Bearer " + service_token,
        CALLER_HEADER: caller_token,
    }
    data = json.dumps(target, ensure_ascii=False).encode("utf-8")
    timeout = cfg.timeout_s
    if "/v1/co/" + target["route"] == UAP_RUN_PATH:
        # 与直连 API 时一样：通用报表运行 API 要等桥较久，读超时不低于 UAP_RUN_TIMEOUT。
        timeout = max(timeout, UAP_RUN_TIMEOUT)
    try:
        resp = send("POST", cfg.url, headers, data, timeout)
    except TransportError as exc:
        raise _failure(0, "unavailable", f"无法连接身份绑定服务（{exc}）", True) from None
    return resp.status, resp.json()


def _data(payload: object) -> dict:
    if isinstance(payload, dict) and payload.get("ok") is True and isinstance(payload.get("data"), dict):
        return payload["data"]
    raise _failure(200, "bad_response", "身份绑定服务返回了无法解析的响应", False)


def _error(status: int, payload: object, accs: list[str]) -> ProxyFailure:
    error = payload.get("error") if isinstance(payload, dict) else None
    error = error if isinstance(error, dict) else {}
    code = error.get("code")
    acc = "、".join(accs)
    if status == 403 and code not in _MESSAGES:
        # 未知的拒绝码一律按无权处理；对方的消息一律不回显（可能带别的账套或往来单位的数字）。
        code = "mgmt_forbidden"
    if status in (403, 409) and code in _MESSAGES:
        return _denied(status, code, error, accs)
    if status == 401:
        return _unauthorized()
    retryable = status in _RETRYABLE
    message = f"身份绑定服务返回 HTTP {status}（账套 {acc}）"
    return _failure(status, code if _plain_code(code) else "bad_response", message, retryable)


def _read_error(status: int, payload: object, acc: str) -> ProxyFailure:
    """通用读取的错误：已知拒绝码换成固定消息；其余按 API 的错误转述，只取 code、message、field、retryable。"""
    error = payload.get("error") if isinstance(payload, dict) else None
    error = error if isinstance(error, dict) else {}
    code = error.get("code")
    if status == 401:
        return _unauthorized()
    known = _READ_DENIED.get((status, code)) if isinstance(code, str) else None
    if known is not None:
        failure = _failure(status, code, known.format(acc=acc), False)
        failure.payload["error"]["hint"] = _HINTS[code]
        return failure
    if status == 400 and code == "forbidden_field":
        return _failure(status, code, _FORBIDDEN_FIELD, False)
    message = error.get("message")
    if not isinstance(message, str) or not message or len(message) > _MESSAGE_MAX:
        message = f"身份绑定服务返回 HTTP {status}（账套 {acc}）"
    retryable = error.get("retryable")
    if not isinstance(retryable, bool):
        retryable = status in _RETRYABLE
    failure = _failure(status, code if _plain_code(code) else "bad_response", message, retryable)
    field = error.get("field")
    if isinstance(field, str) and 0 < len(field) <= _FIELD_MAX:
        failure.payload["error"]["field"] = field
    return failure


def _unauthorized() -> ProxyFailure:
    message = "身份绑定服务拒绝了本服务的令牌（检查 person_proxy.token_file）"
    return _failure(401, "proxy_unauthorized", message, False)


def _plain_code(code: object) -> bool:
    """只透传形如 snake_case 的短错误码，其余（可能夹带内容）一律换成 bad_response。"""
    return isinstance(code, str) and bool(_CODE.match(code))


def _denied(status: int, code: str, error: dict, accs: list[str]) -> ProxyFailure:
    missing = _missing(error.get("accs_missing"), accs) if code == "binding_missing" else []
    failure = _failure(status, code, _MESSAGES[code].format(acc="、".join(missing or accs)), False)
    failure.payload["error"]["hint"] = _HINTS[code]
    if missing:
        failure.payload["error"]["accs_missing"] = missing
    return failure


def _whole(data: dict) -> dict:
    """全有或全无：API 部分账套失败时仍回 200（complete 为 false），这时整体按失败处理，不返回已取到的账套。"""
    if data.get("complete") is False:
        raise _failure(200, "incomplete", "部分账套查询失败，为免只给出部分数据，本次不返回结果；稍后重试", True)
    return data


def _missing(raw: object, accs: list[str]) -> list[str]:
    """accs_missing 只保留本次请求里的三位账套号，其余一概丢弃。"""
    if not isinstance(raw, list):
        return []
    return [a for a in accs if a in raw and _ACC.match(a)]


def _failure(status: int, code: str, message: str, retryable: bool) -> ProxyFailure:
    return ProxyFailure({"status": status, "error": {"code": code, "message": message, "retryable": retryable}})
