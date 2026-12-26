"""离线校验 Bearer JWT。按 (iss, aud) 找到唯一的信任项，再用它的 JWKS 验签。

权限只认信任项里配置的声明（值必须是布尔 true，字符串 "true" 不算），或者 scope/scp 里配置的 scope。
配置了 accounts_claim 时，令牌只能操作该声明列出的账套，并且仍然受 U8CO_ACCOUNTS 限制。
信任项写了 accounts 时再与之取交集（静态上限，令牌声明放不宽它）。
经营管理权限（Caller.mgmt）同样只认信任项的 mgmt_claim / mgmt_scope / mgmt_role；信任项没配时一律为 false。
Caller.subject 是令牌的 sub：幂等记录、频率名额、审计的终端用户都按「信任项:客户端:sub」区分，不只看 azp。
perm_evaluate、on_behalf_header、operators、stats 直接取自信任项（缺省 false），令牌里的声明不能打开它们。
信任项写了 write_role / read_role / mgmt_role 时，roles_claim 列表里有该角色同样授权。
拒绝令牌抛 TokenRefused：对外是同一类 401，原因（refusal）只给本机命令 u8co-api oidc test-token 使用。
"""

from __future__ import annotations

import re
from dataclasses import dataclass

import jwt

from u8co_api.caller_rules import OperatorRule
from u8co_api.errors import ApiError, unauthorized
from u8co_api.jwks import Jwk, JwksCache, JwksRegistry
from u8co_api.trust import TrustEntry

_ACCOUNT = re.compile(r"^[0-9]{3}\Z")
_SPLIT = re.compile(r"[\s,]+")
_DECODE_REASONS = (
    (jwt.ExpiredSignatureError, "expired"),
    (jwt.ImmatureSignatureError, "not_yet_valid"),
    (jwt.InvalidSignatureError, "signature"),
    (jwt.MissingRequiredClaimError, "claim_missing"),
)


@dataclass(frozen=True)
class Refusal:
    """拒绝的原因。entry 是已匹配到的信任项；found、expected 是令牌里的值和信任项要求的值。"""

    reason: str
    entry: str = ""
    found: object = None
    expected: object = None


class TokenRefused(ApiError):
    def __init__(self, refusal: Refusal, message: str = "") -> None:
        public = unauthorized(message) if message else unauthorized()
        super().__init__(public.status, public.code, public.message)
        self.refusal = refusal


@dataclass(frozen=True)
class Caller:
    client_id: str
    name: str
    write: bool = False
    read: bool = False
    # None 表示令牌不限制账套（信任项没配 accounts_claim）。
    accounts: frozenset[str] | None = None
    # 经营管理查询（/v1/co/mgmt/*）。写权限不代替它。
    mgmt: bool = False
    # 令牌的 sub（去掉首尾空白，最多 200 字符）；没有时为空串。
    subject: str = ""
    # 信任项的 perm_evaluate：可以调 perm/evaluate、perm/check_operations（查别的操作员的权限）。
    perm_evaluate: bool = False
    # 信任项的 on_behalf_header：机器调用方代人调用时，审计的终端用户取 U8CO_USER_HEADER 头。
    on_behalf_header: bool = False
    # 信任项的 operators：可用的 U8 登录操作员；None 表示不限。令牌里的声明不能改它。
    operators: OperatorRule | None = None
    # 信任项的 stats：可以查调用统计（/v1/co/stats/*）。
    stats: bool = False
    # 信任项的 account_ops：可以调用测试账套维护路由（/v1/co/accounts/*）。
    account_ops: bool = False
    # 跨凭据不变的调用方标识：调用方密钥填 name，同名密钥轮换后仍是同一个调用方；OIDC 令牌为空串。
    identity: str = ""


def bearer_token(header: str | None) -> str:
    if not header:
        raise unauthorized()
    scheme, _, token = header.partition(" ")
    if scheme.lower() != "bearer" or not token.strip():
        raise unauthorized()
    return token.strip()


def verify_bearer(token: str, trust: tuple[TrustEntry, ...], keys: JwksCache | JwksRegistry, leeway: int) -> Caller:
    """trust 是当前启用的信任项。"""
    spec = _spec(token, trust)
    alg, kid = _header(token, spec)
    key = _signing(keys, spec, kid, alg)
    payload = _decode(token, key, spec, (alg, leeway))
    return caller_from(payload, spec)


def _spec(token: str, trust: tuple[TrustEntry, ...]) -> TrustEntry:
    if not trust:
        raise TokenRefused(Refusal("no_trust"), "尚未配置信任的发行者")
    issuer, audiences = peek(token)
    found = [item for item in trust if item.issuer == issuer and item.audience in audiences]
    if len(found) != 1:
        raise TokenRefused(_unmatched(trust, issuer, audiences, found), "访问令牌的发行者或受众不匹配")
    return found[0]


def _unmatched(trust: tuple[TrustEntry, ...], issuer: str, audiences: frozenset[str], found: list) -> Refusal:
    if found:
        return Refusal("ambiguous", found=sorted(audiences))
    same = [item for item in trust if item.issuer == issuer]
    if not same:
        return Refusal("issuer", found=issuer, expected=sorted({item.issuer for item in trust}))
    if not audiences:
        return Refusal("claim_missing", found="aud")
    entry = same[0].name if len(same) == 1 else ""
    return Refusal("audience", entry, sorted(audiences), [item.audience for item in same])


def _signing(keys: JwksCache | JwksRegistry, spec: TrustEntry, kid: str, alg: str):
    cache = keys if isinstance(keys, JwksCache) else keys.for_source(spec.key_source)
    try:
        found: Jwk = cache.signing_key(kid)
    except ApiError as exc:
        if exc.status != 401:
            raise
        raise TokenRefused(Refusal("unknown_kid", spec.name), exc.message) from exc
    # 密钥类型必须与算法一致；JWKS 声明了 alg 时也必须一致。
    mismatch = found.kty != ("EC" if alg.startswith("ES") else "RSA")
    if mismatch or (found.alg is not None and found.alg != alg):
        raise TokenRefused(Refusal("key_type", spec.name, alg, found.alg or found.kty), "令牌算法与签名密钥不匹配")
    return found.key


def peek(token: str) -> tuple[str, frozenset[str]]:
    """未验签的 (iss, aud)，只用来选信任项。"""
    try:
        payload = jwt.decode(token, options=_PEEK)
    except jwt.PyJWTError as exc:
        raise TokenRefused(Refusal("not_jwt")) from exc
    issuer = payload.get("iss")
    if not isinstance(issuer, str) or not issuer:
        raise TokenRefused(Refusal("claim_missing", found="iss"))
    return issuer, _audiences(payload.get("aud"))


def _audiences(raw: object) -> frozenset[str]:
    if isinstance(raw, str) and raw:
        return frozenset({raw})
    if isinstance(raw, list):
        return frozenset(item for item in raw if isinstance(item, str) and item)
    return frozenset()


def _header(token: str, spec: TrustEntry) -> tuple[str, str]:
    try:
        header = jwt.get_unverified_header(token)
    except jwt.PyJWTError as exc:
        raise TokenRefused(Refusal("not_jwt")) from exc
    alg = header.get("alg")
    kid = header.get("kid")
    if alg not in spec.algorithms:
        refusal = Refusal("algorithm", spec.name, str(alg), list(spec.algorithms))
        raise TokenRefused(refusal, "令牌算法或密钥标识不被接受")
    if not isinstance(kid, str) or not kid:
        raise TokenRefused(Refusal("kid", spec.name), "令牌算法或密钥标识不被接受")
    return alg, kid


_PEEK = {
    "verify_signature": False,
    "verify_aud": False,
    "verify_iss": False,
    "verify_exp": False,
    "verify_nbf": False,
    "verify_iat": False,
}


def _decode(token: str, key, spec: TrustEntry, rule: tuple[str, int]) -> dict:
    alg, leeway = rule
    try:
        payload = jwt.decode(
            token,
            key,
            algorithms=[alg],
            audience=spec.audience,
            issuer=spec.issuer,
            leeway=leeway,
            options={"require": ["exp", "iss", "aud"]},
        )
    except jwt.PyJWTError as exc:
        raise TokenRefused(_decode_refusal(exc, spec)) from exc
    if not isinstance(payload, dict):
        raise TokenRefused(Refusal("invalid", spec.name))
    return payload


def _decode_refusal(exc: jwt.PyJWTError, spec: TrustEntry) -> Refusal:
    reason = next((name for kind, name in _DECODE_REASONS if isinstance(exc, kind)), "invalid")
    claim = exc.claim if isinstance(exc, jwt.MissingRequiredClaimError) else None
    return Refusal(reason, spec.name, claim)


def caller_from(payload: dict, spec: TrustEntry) -> Caller:
    scopes = _scopes(payload)
    roles = roles_of(payload, spec.roles_claim)
    return Caller(
        client_id=_client(payload),
        name=spec.name,
        write=_granted(payload, spec.write_claim, spec.write_scope, scopes) or spec.write_role in roles,
        read=_granted(payload, spec.read_claim, spec.read_scope, scopes) or spec.read_role in roles,
        accounts=_allowed_accounts(payload, spec),
        mgmt=_mgmt(payload, spec, scopes) or spec.mgmt_role in roles,
        subject=_subject(payload),
        perm_evaluate=spec.perm_evaluate,
        on_behalf_header=spec.on_behalf_header,
        operators=spec.operators,
        stats=spec.stats,
        account_ops=spec.account_ops,
    )


def caller_key(caller: Caller) -> str:
    """「信任项:客户端」，令牌有 sub 且与客户端不同时再加「:sub」。幂等记录、频率名额按它区分调用方：
    同一个 azp 下的两个用户互不可见、互不挤占。调用方密钥只按 name（信任项与密钥不会同名，name 里没有冒号）。"""
    if caller.identity:
        return caller.identity
    text = f"{caller.name}:{caller.client_id}"
    if caller.subject and caller.subject != caller.client_id:
        text += f":{caller.subject}"
    return text


def _mgmt(payload: dict, spec: TrustEntry, scopes: frozenset[str]) -> bool:
    if not spec.mgmt_claim and not spec.mgmt_scope:
        return False
    if spec.mgmt_claim and payload.get(spec.mgmt_claim) is True:
        return True
    return bool(spec.mgmt_scope) and spec.mgmt_scope in scopes


def _granted(payload: dict, claim: str, scope: str, scopes: frozenset[str]) -> bool:
    if payload.get(claim) is True:
        return True
    return bool(scope) and scope in scopes


def claim_at(payload: dict, path: str) -> object:
    """按声明名取值；顶层没有同名声明时按点号路径取嵌套的值。没有时为 None。"""
    if path in payload:
        return payload[path]
    node: object = payload
    for part in path.split("."):
        if not isinstance(node, dict) or part not in node:
            return None
        node = node[part]
    return node


def roles_of(payload: dict, path: str) -> frozenset[str]:
    """角色声明里的角色名：字符串、字符串列表，或键为角色名、值都是对象的对象（及这种对象的列表）。"""
    raw = claim_at(payload, path)
    found: set[str] = set()
    for item in raw if isinstance(raw, list) else [raw]:
        if isinstance(item, str):
            found.add(item)
        elif isinstance(item, dict) and all(isinstance(value, dict) for value in item.values()):
            found.update(item)
    # 空串是「不按角色授权」的写法，不能被令牌命中。
    found.discard("")
    return frozenset(found)


def _scopes(payload: dict) -> frozenset[str]:
    found: set[str] = set()
    for key in ("scope", "scp"):
        raw = payload.get(key)
        if isinstance(raw, str):
            found.update(raw.split())
        elif isinstance(raw, list):
            found.update(item for item in raw if isinstance(item, str))
    return frozenset(found)


def _allowed_accounts(payload: dict, spec: TrustEntry) -> frozenset[str] | None:
    # 令牌账套声明（信任项配了 accounts_claim 时）∩ 信任项静态上限（写了 accounts 时）；两者都没配为 None（不限）。
    found = _accounts(payload.get(spec.accounts_claim)) if spec.accounts_claim else None
    if spec.accounts is None:
        return found
    cap = frozenset(spec.accounts)
    return cap if found is None else found & cap


def _accounts(raw: object) -> frozenset[str]:
    # 列表或逗号、空格分隔的字符串。不是三位数字的项忽略，只会收窄权限。
    if isinstance(raw, str):
        raw = _SPLIT.split(raw.strip())
    if not isinstance(raw, list):
        return frozenset()
    return frozenset(item for item in raw if isinstance(item, str) and _ACCOUNT.fullmatch(item))


def _subject(payload: dict) -> str:
    value = payload.get("sub")
    if isinstance(value, str) and value.strip():
        return value.strip()[:200]
    return ""


def _client(payload: dict) -> str:
    for key in ("azp", "client_id", "sub"):
        value = payload.get(key)
        if isinstance(value, str) and value.strip():
            return value.strip()[:200]
    return "unknown"
