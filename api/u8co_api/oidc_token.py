"""u8co-api oidc test-token：用与服务相同的校验处理一个访问令牌，给出命中的信任项和权限，或拒绝的确切原因。

原因只在这个本机命令里给出，HTTP 的 401 不变。令牌不记录、不保存；输出只含声明名，以及 iss、aud、exp、
scope / scp 和角色的值。
"""

from __future__ import annotations

from collections.abc import Callable, Mapping
from datetime import datetime, timezone

import jwt

from u8co_api import oidc_discover
from u8co_api.auth import Caller, Refusal, TokenRefused, claim_at, roles_of, verify_bearer
from u8co_api.caller_keys_file import format_time, is_key_token
from u8co_api.co_compat_scope import granted_accounts
from u8co_api.config import Settings, parse_accounts, parse_leeway
from u8co_api.errors import ApiError
from u8co_api.file_store import StoreError
from u8co_api.jwks import JwksRegistry
from u8co_api.trust import TrustEntry, enabled

_SHOWN = ("iss", "aud", "exp", "scope", "scp")
_TEXT = {
    "no_trust": "无已启用的信任项",
    "not_jwt": "不是 JWT；提供方缺省签发不透明令牌时，要改成签发 JWT",
    "issuer": "没有这个发行者的信任项",
    "disabled": "匹配的信任项已停用",
    "audience": "受众不一致",
    "ambiguous": "令牌的受众同时匹配多个信任项",
    "algorithm": "签名算法不在信任项允许的算法里",
    "kid": "令牌头里没有 kid",
    "unknown_kid": "提供方的签名公钥里没有令牌所用的密钥（kid）",
    "key_type": "签名算法与提供方公钥的类型不一致",
    "signature": "签名无效",
    "expired": "令牌已过期",
    "not_yet_valid": "令牌尚未生效（nbf / iat 晚于当前时间），请核对双方时钟",
    "claim_missing": "令牌缺少必需的声明",
    "invalid": "令牌内容不合规则",
}


def check_token(text: str, entries: tuple[TrustEntry, ...], env: Mapping[str, str]) -> dict:
    """text 是标准输入读到的内容；entries 是全部信任项（含停用的）。拒绝时抛 StoreError，code 为原因。"""
    token = _bare(text)
    payload = _unverified(token)
    leeway = _setting(parse_leeway, env.get("U8CO_JWT_LEEWAY", "").strip() or "60")
    try:
        caller = verify_bearer(token, enabled(entries), JwksRegistry(()), leeway)
    except TokenRefused as exc:
        raise _refused(exc.refusal, payload, entries) from None
    except ApiError as exc:
        raise _no_keys(exc, payload) from None
    return _accepted(caller, payload, _named(entries, caller.name), env)


def _bare(text: str) -> str:
    token = text.strip()
    if token.lower().startswith("bearer "):
        token = token[7:].strip()
    if not token:
        raise StoreError("从标准输入给出访问令牌", "usage")
    if is_key_token(token):
        raise StoreError("这是调用方密钥，不是 OIDC 访问令牌", "not_jwt")
    return token


def _setting(parse: Callable, raw: str):
    # 启动配置的解析函数用 SystemExit 报错，命令里要按同样的格式输出。
    try:
        return parse(raw)
    except SystemExit as exc:
        raise StoreError(str(exc)) from None


def _unverified(token: str) -> dict:
    try:
        payload = jwt.decode(token, options={"verify_signature": False})
    except jwt.PyJWTError:
        return {}
    return payload if isinstance(payload, dict) else {}


def _named(entries: tuple[TrustEntry, ...], name: str) -> TrustEntry | None:
    return next((entry for entry in entries if entry.name == name), None)


def _claims(payload: dict, entry: TrustEntry | None) -> dict:
    values = {key: payload[key] for key in _SHOWN if key in payload}
    paths = ["roles"]
    # 信任项按角色授权时，另给它的角色声明里的角色名。
    if entry is not None and (entry.write_role or entry.read_role or entry.mgmt_role):
        paths.append(entry.roles_claim)
    for path in paths:
        if isinstance(claim_at(payload, path), list | dict):
            values[path] = sorted(roles_of(payload, path))
    return {"names": sorted(payload), "values": values}


# ---- 拒绝 ----


def _refused(refusal: Refusal, payload: dict, entries: tuple[TrustEntry, ...]) -> StoreError:
    refusal = _disabled(refusal, payload, entries) or refusal
    detail: dict = {"claims": _claims(payload, _named(entries, refusal.entry))}
    for key in ("entry", "found", "expected"):
        value = getattr(refusal, key)
        if value not in (None, ""):
            detail[key] = value
    return StoreError(_message(refusal, payload), refusal.reason, detail=detail)


def _disabled(refusal: Refusal, payload: dict, entries: tuple[TrustEntry, ...]) -> Refusal | None:
    if refusal.reason not in ("no_trust", "issuer", "audience"):
        return None
    audiences = payload.get("aud")
    audiences = audiences if isinstance(audiences, list) else [audiences]
    for entry in entries:
        if entry.disabled and entry.issuer == payload.get("iss") and entry.audience in audiences:
            return Refusal("disabled", entry.name)
    return None


def _message(refusal: Refusal, payload: dict) -> str:
    text = _TEXT[refusal.reason]
    if refusal.entry:
        text = f"信任项 {refusal.entry}：{text}"
    if refusal.reason == "claim_missing":
        return f"{text}: {refusal.found}"
    if refusal.reason == "expired":
        return f"{text}（到期时间 {_time(payload.get('exp'))}）"
    if refusal.found not in (None, ""):
        text += f"；令牌里是 {_listed(refusal.found)}"
    if refusal.expected not in (None, ""):
        text += f"；信任配置要求 {_listed(refusal.expected)}"
    return text


def _listed(value: object) -> str:
    return "、".join(str(item) for item in value) if isinstance(value, list) else str(value)


def _no_keys(error: ApiError, payload: dict) -> StoreError:
    # 取公钥失败是层层包装的 ApiError，最里层的说明和原始异常最具体。
    while isinstance(error.__cause__, ApiError):
        error = error.__cause__
    message = f"取不到提供方的签名公钥：{error.message}"
    if error.__cause__ is not None:
        message += f"（{oidc_discover.explain(error)[1]}）"
    return StoreError(message, "keys_unavailable", detail={"claims": _claims(payload, None)})


# ---- 通过 ----


def _time(value: object) -> str:
    try:
        return format_time(datetime.fromtimestamp(float(value), timezone.utc))
    except (TypeError, ValueError, OverflowError, OSError):
        return str(value)


def _accepted(caller: Caller, payload: dict, entry: TrustEntry, env: Mapping[str, str]) -> dict:
    accounts, warnings = _accounts(caller, env)
    if not (caller.read or caller.write or caller.mgmt):
        warnings.append("令牌已通过验证，但无读、写、经营管理中的任何权限")
    rule = caller.operators
    result = {
        "entry": caller.name,
        "valid_until": _time(payload.get("exp")),
        # 写权限含读。
        "read": caller.read or caller.write,
        "write": caller.write,
        "mgmt": caller.mgmt,
        "accounts": accounts,
        "operators": None if rule is None else {"allow": sorted(rule.allow), "deny": sorted(rule.deny)},
    }
    out = {"ok": True, "result": result, "claims": _claims(payload, entry)}
    if warnings:
        out["warning"] = "；".join(warnings)
    return out


def _accounts(caller: Caller, env: Mapping[str, str]) -> tuple[object, list[str]]:
    allowed = _setting(parse_accounts, env.get("U8CO_ACCOUNTS", ""))
    if allowed:
        found: object = sorted(granted_accounts(Settings(accounts=allowed), caller))
    else:
        found = "all" if caller.accounts is None else sorted(caller.accounts)
    warnings = ["本命令的环境里没有 U8CO_ACCOUNTS，账套只按令牌和信任项计算"] if not allowed else []
    if found == []:
        warnings.append("没有可用的账套")
    return found, warnings
