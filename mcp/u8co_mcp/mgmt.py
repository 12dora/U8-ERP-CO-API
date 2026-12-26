"""经营管理查询工具（u8_mgmt_*）：定义、令牌声明检查和请求体。

只在配置了 mgmt、enabled 为 true、且当前令牌的 JWT 载荷里 mgmt.claim 声明为 true，或配置了 mgmt.scope 且
令牌的 scope / scp 含这个值时列出（与 API 信任项的 mgmt_claim / mgmt_scope 对应）。
本服务只解码载荷决定列不列（不验签），API 仍会校验签名和权限。
请求体：stdio 方式下 logins 由配置的各账套登录注入（账套、操作员、口令），工具参数只选账套和期间；
incoming 方式（person_proxy）下不带任何登录，一次交给身份绑定服务，以调用者本人的 U8 操作员执行（多账套全有或全无）。
没给 accounts 时取配置的账套；配了账套声明名（mgmt.accounts_claim，与 API 信任项的 accounts_claim 对应）时
只取其中令牌授权的账套，令牌没有这个声明时一个也不取。
"""

from __future__ import annotations

import base64
import binascii
import calendar
import datetime as dt
import json
import re

from u8co_mcp.config import MgmtConfig, read_secret_file
from u8co_mcp.mgmt_tools import START_OF_YEAR
from u8co_mcp.mgmt_tools import tool_list as tool_list

_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}\Z")
_ACCS_SPLIT = re.compile(r"[\s,]+")
_ACC = re.compile(r"^[0-9]{3}\Z")

# 工具名 → API 路由（/v1/co/ 之后）
ROUTES = {
    "u8_mgmt_overview": "mgmt/overview",
    "u8_mgmt_pnl": "mgmt/pnl",
    "u8_mgmt_sales": "mgmt/sales",
    "u8_mgmt_arap": "mgmt/arap",
    "u8_mgmt_cash_stock": "mgmt/cash_stock",
    "u8_mgmt_bs": "mgmt/bs",
    "u8_mgmt_ratios": "mgmt/ratios",
    "u8_mgmt_ops": "mgmt/ops",
}
# 工具名 → 身份绑定服务的路由名（person_proxy 协议里的 route）
PROXY_ROUTES = {
    "u8_mgmt_overview": "reports/mgmt/overview",
    "u8_mgmt_pnl": "reports/mgmt/pnl",
    "u8_mgmt_sales": "reports/mgmt/sales",
    "u8_mgmt_arap": "reports/mgmt/arap_terms",
    "u8_mgmt_cash_stock": "reports/mgmt/cash_stock",
    "u8_mgmt_bs": "reports/mgmt/bs",
    "u8_mgmt_ratios": "reports/mgmt/ratios",
    "u8_mgmt_ops": "reports/mgmt/ops",
}
_BASE_ARGS = ("accounts", "fiscal_year", "period_from", "period_to", "consolidate")


class MgmtArgsError(ValueError):
    """参数组合不对。args[0] 是中文说明，field 是参数名。"""

    def __init__(self, message: str, field: str = ""):
        super().__init__(message)
        self.field = field


def token_claims(token: str) -> dict:
    """解码 JWT 载荷（不验签）。不是 JWT 或解不出对象时返回空字典。"""
    parts = token.split(".")
    if len(parts) != 3 or not parts[1]:
        return {}
    segment = parts[1] + "=" * (-len(parts[1]) % 4)
    try:
        payload = json.loads(base64.urlsafe_b64decode(segment.encode("ascii")).decode("utf-8"))
    except (ValueError, UnicodeError, binascii.Error):
        return {}
    return payload if isinstance(payload, dict) else {}


def is_caller_key(token: str) -> bool:
    """API 服务签发的调用方密钥（u8co_ 开头），不是 JWT。"""
    return token.startswith("u8co_")


def has_claim(token: str, claim: str) -> bool:
    return token_claims(token).get(claim) is True


def token_scopes(claims: dict) -> frozenset[str]:
    """scope（空格分隔的字符串或数组）和 scp 里的值，与 API 的解析相同。"""
    found: set[str] = set()
    for key in ("scope", "scp"):
        raw = claims.get(key)
        if isinstance(raw, str):
            found.update(raw.split())
        elif isinstance(raw, list):
            found.update(item for item in raw if isinstance(item, str))
    return frozenset(found)


def allowed(token: str, mgmt: MgmtConfig) -> bool:
    """令牌带 mgmt.claim 声明（true），或配置了 mgmt.scope 且令牌的 scope 含它。
    API 的调用方密钥看不出权限：按有权处理，由 API 判断；身份绑定服务按令牌的 sub 找人，不能用密钥。"""
    if is_caller_key(token):
        return mgmt.person_proxy is None
    claims = token_claims(token)
    if claims.get(mgmt.claim) is True:
        return True
    return bool(mgmt.scope) and mgmt.scope in token_scopes(claims)


def token_accounts(token: str, mgmt: MgmtConfig) -> frozenset[str] | None:
    """令牌账套声明里的账套（数组，或逗号、空格分隔的字符串，同 API 的解析）。没配声明名时返回 None（不收窄，
    由 API 判断），调用方密钥也是；令牌没有这个声明，或值不是数组、字符串时返回空集。不是三位数字的项忽略。"""
    if not mgmt.accounts_claim or is_caller_key(token):
        return None
    raw = token_claims(token).get(mgmt.accounts_claim)
    if isinstance(raw, str):
        raw = _ACCS_SPLIT.split(raw.strip())
    if not isinstance(raw, list):
        return frozenset()
    return frozenset(item for item in raw if isinstance(item, str) and _ACC.match(item))


# ---- 请求体 ----


def build_body(
    mgmt: MgmtConfig, name: str, args: dict, today: dt.date, granted: frozenset[str] | None = None
) -> tuple[str, dict, list[str]]:
    """stdio 方式：返回 (路由, 请求体, 用到的口令)。granted 是令牌授权的账套（None 表示不限），只用于缺省账套。
    参数组合不对抛 MgmtArgsError；口令文件不可用抛 ConfigError。"""
    if mgmt.person_proxy is not None:
        raise AssertionError("person_proxy 方式不能注入共用登录")
    accs, params = _params(mgmt, name, args, granted)
    year, period_to = args["fiscal_year"], args["period_to"]
    passwords: list[str] = []
    logins = []
    login_date = _login_date(year, period_to, today)
    for acc in accs:
        account = mgmt.account(acc)
        assert account is not None
        password = read_secret_file(account.password_file, f" {acc} 账套的 U8 口令")
        passwords.append(password)
        login = {"acc": acc, "operator": account.operator, "password": password, "year": str(year), "date": login_date}
        logins.append(login)
    body: dict = {"logins": logins}
    body.update(params)
    if "consolidate" in args:
        body["consolidate"] = args["consolidate"]
    return ROUTES[name], body, passwords


def person_request(
    mgmt: MgmtConfig, name: str, args: dict, granted: frozenset[str] | None = None
) -> tuple[str, list[str], dict]:
    """incoming 方式：返回 (身份绑定服务的路由名, 账套, 不含任何登录的请求体)。全部账套一次交给身份绑定服务，
    由它为每个账套注入调用者本人的登录后调一次 API（合并照常在 API 里做）。"""
    accs, params = _params(mgmt, name, args, granted)
    if "consolidate" in args:
        params["consolidate"] = args["consolidate"]
    return PROXY_ROUTES[name], accs, params


def _params(mgmt: MgmtConfig, name: str, args: dict, granted: frozenset[str] | None) -> tuple[list[str], dict]:
    """校验参数，返回 (账套, 除登录和 consolidate 以外的请求体)。
    period_from 缺省：资产负债表和比率为 1（年初），其余等于 period_to。"""
    year = args["fiscal_year"]
    period_to = args["period_to"]
    period_from = args.get("period_from", 1 if name in START_OF_YEAR else period_to)
    if period_from > period_to:
        raise MgmtArgsError("period_from 不能大于 period_to", "period_from")
    accs = _accounts(mgmt, args.get("accounts"), granted)
    as_of = args.get("as_of")
    if as_of is not None:
        _check_date(as_of)
    buckets = args.get("buckets")
    if buckets is not None and buckets != sorted(set(buckets)):
        raise MgmtArgsError("buckets 必须严格升序、不能重复", "buckets")
    params: dict = {"fiscal_year": year, "period_from": period_from, "period_to": period_to}
    for key, value in args.items():
        if key not in _BASE_ARGS:
            params[key] = value
    return accs, params


def _accounts(mgmt: MgmtConfig, given: list[str] | None, granted: frozenset[str] | None) -> list[str]:
    if given is None:
        accs = [item.acc for item in mgmt.accounts if granted is None or item.acc in granted]
        if not accs:
            raise MgmtArgsError("令牌没有配置里任何账套的权限", "accounts")
        return accs
    if len(set(given)) != len(given):
        raise MgmtArgsError("accounts 里的账套不能重复", "accounts")
    return list(given)


def _check_date(text: str) -> None:
    try:
        ok = bool(_DATE.match(text)) and dt.date.fromisoformat(text) is not None
    except ValueError:
        ok = False
    if not ok:
        raise MgmtArgsError("as_of 必须是 yyyy-MM-dd 格式的日期", "as_of")


def _login_date(year: int, period_to: int, today: dt.date) -> str:
    """登录日期要落在查询年度内：本年用今天，往年用 period_to 的月末（自然月口径）。"""
    if today.year == year:
        return today.isoformat()
    last = calendar.monthrange(year, period_to)[1]
    return dt.date(year, period_to, last).isoformat()
