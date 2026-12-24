"""每日设置监视里的操作员权限自检：写入操作缺权限，或操作员不存在、已停用时推 down。

调 u8co-api 的 perm/check_operations（只读，不登录 U8）：缺省范围（只读例外已开放的操作）调一次，perm_check.operators
清单的每一项另调一次。按 callers 开放而信任项没写明操作员的操作，缺省范围查不到人，要靠清单检查。
监视配置没写 perm_check 时不做。所有调用合起来一个操作员都没检查到也推 down。不记状态：有问题每次都报，处理后自动恢复。
"""

from __future__ import annotations

from co.client.u8co_api_http import ApiEndpoint, resolve_api_token, resolve_api_url
from co.client.u8co_errors import U8CoError
from co.client.u8co_perm_check import check_operations, problem_lines
from co.e2e.settings_watch_conf import PermCheckConf, PermOperator, operator_key

_SHOW = 3


def fetch(conf: PermCheckConf) -> dict:
    """返回 {"replies": [缺省范围的结果, 清单各项的结果…]}；任一次失败抛 RuntimeError，消息不带地址和令牌。"""
    try:
        ep = ApiEndpoint(resolve_api_url(conf.api_url), resolve_api_token(conf.token_file))
        replies = [_call(ep, None, "")]
        for index, entry in enumerate(conf.operators):
            replies.append(_call(ep, _scope(entry), f"（perm_check.operators[{index}]）"))
    except SystemExit:  # 原文带本机路径，不推给监控
        raise RuntimeError("API 地址或访问令牌文件不可用") from None
    return {"replies": replies}


def _scope(entry: PermOperator) -> dict:
    return {"accounts": list(entry.accounts), "operators": [entry.operator], "operations": list(entry.operations)}


def _call(ep: ApiEndpoint, scope: dict | None, where: str) -> dict:
    try:
        return check_operations(ep, scope)
    except U8CoError as exc:
        raise RuntimeError(f"u8co-api 返回 {exc.status} {exc.code}{where}") from None


def verdict(ops, conf: PermCheckConf) -> tuple[str, str]:
    """(up / down, 消息)。缺省范围里没有登记依据的操作不算问题，用命令行 perm-check 查看。"""
    try:
        default, *listed = ops.permissions(conf)["replies"]
        merged = _merged([default, *listed])
        lines = _unknown_ids(listed) + problem_lines(merged)
    except (RuntimeError, ValueError, KeyError, TypeError) as exc:
        return "down", "操作员权限自检失败：" + (str(exc)[:100] or type(exc).__name__)
    if not lines:
        return "up", f"操作员权限无缺失（检查 {_operator_count(merged)} 人）"
    more = f" 等 {len(lines)} 项" if len(lines) > _SHOW else ""
    return "down", "操作员权限自检有问题：" + "；".join(lines[:_SHOW]) + more


def _merged(replies: list[dict]) -> dict:
    """各次结果按（账套、操作员）合成一行，同一处缺失只报一次。"""
    accounts: dict[str, dict[str, dict]] = {}
    for account in (one for reply in replies for one in reply["accounts"]):
        users = accounts.setdefault(account["acc"], {})
        for row in account["operators"]:
            known = users.setdefault(operator_key(row["operator"]), {**row, "operations": []})
            known["operations"] += row["operations"]
            if row["user"] != "active":  # 各次查询状态不一致时按有问题的报
                known["user"] = row["user"]
    return {"accounts": [{"acc": acc, "operators": list(users.values())} for acc, users in accounts.items()]}


def _unknown_ids(listed: list[dict]) -> list[str]:
    """清单里写的操作编号没有登记依据（多半是写错了），没有检查到权限，按清单项各报一行。"""
    lines = []
    for index, reply in enumerate(listed):
        ids = list(dict.fromkeys(one for account in reply["accounts"] for one in account.get("undeclared") or ()))
        if ids:
            more = f" 等 {len(ids)} 个" if len(ids) > _SHOW else ""
            lines.append(f"perm_check.operators[{index}] 的操作编号没有登记依据：{'、'.join(ids[:_SHOW])}{more}")
    return lines


def _operator_count(merged: dict) -> int:
    return len({operator_key(row["operator"]) for account in merged["accounts"] for row in account["operators"]})
