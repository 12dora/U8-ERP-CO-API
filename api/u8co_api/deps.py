"""路由依赖：从 Authorization 头取出并校验调用方。"""

from __future__ import annotations

from fastapi import Request

from u8co_api.auth import Caller, bearer_token, caller_key, verify_bearer
from u8co_api.caller_keys import KeyRefused
from u8co_api.caller_keys_file import is_key_token
from u8co_api.errors import unauthorized


def current_caller(request: Request) -> Caller:
    token = bearer_token(request.headers.get("authorization"))
    if is_key_token(token):
        caller = _key_caller(request, token)
    else:
        state = request.app.state
        caller = verify_bearer(token, state.trust.entries(), state.jwks, state.settings.jwt_leeway)
    request.state.caller_id = caller.client_id
    request.state.trust_name = caller.name
    # 名额键（同 co_routes.co_slot）、令牌 sub 与是否信任终端用户头（co_service.remember_user 用）。
    request.state.caller_key = caller_key(caller)
    request.state.token_sub = caller.subject or None
    request.state.on_behalf_header = caller.on_behalf_header
    # 信任项的 operators（co_service.check_operators 在联系桥之前统一检查）。
    request.state.operator_rule = caller.operators
    return caller


def _key_caller(request: Request, token: str) -> Caller:
    """调用方密钥。对外一律同一个 401；原因和密钥编号记在审计行的 auth_reason、auth_key。"""
    store = request.app.state.caller_keys
    peer = request.client.host if request.client is not None else None
    try:
        if store is None:
            raise KeyRefused("not_configured")
        return store.verify(token, peer)
    except KeyRefused as exc:
        request.state.auth_reason = exc.reason
        request.state.auth_key = exc.key_id
    raise unauthorized()
