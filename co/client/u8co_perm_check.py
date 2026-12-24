"""写入操作的权限自检 perm/check_operations：调 API 服务（Bearer 令牌），不连桥，不要 U8 口令。命令行和每日设置监视共用。

令牌要来自信任项写了 perm_evaluate: true 的调用方。
"""

from __future__ import annotations

from typing import Any

from co.client.u8co_api_http import ApiEndpoint, api_request

ROUTE = "/v1/co/perm/check_operations"
NOTHING_CHECKED = "没有检查任何操作员：令牌没有可用账套，或已开放的操作没有写明操作员"
_STATES = {"missing": "操作员不存在", "disabled": "操作员已停用"}


def check_operations(ep: ApiEndpoint, scope: dict[str, Any] | None = None) -> dict[str, Any]:
    """scope 可带 year、accounts、operators、operations；没给的不发，由服务按只读例外展开。"""
    return api_request(ep, "POST", ROUTE, {key: value for key, value in (scope or {}).items() if value})


def problem_lines(reply: dict[str, Any]) -> list[str]:
    """自检发现的问题，每个操作员一行：不存在、已停用，或缺的功能权限（任一即可的用 / 隔开）。
    一个操作员都没有检查时也是问题；没有问题时为空。没有登记依据的操作不算。"""
    rows = [(account["acc"], row) for account in reply["accounts"] for row in account["operators"]]
    if not rows:
        return [NOTHING_CHECKED]
    found = ((f"{acc} {row['operator']}", _problem(row)) for acc, row in rows)
    return [f"{who} {text}" for who, text in found if text]


def _problem(row: dict[str, Any]) -> str:
    if row["user"] != "active":
        return _STATES[row["user"]]
    needs = [need for one in row["operations"] for need in one["missing"]]
    texts = dict.fromkeys("/".join(_code(code) for code in need["any_of"]) for need in needs)
    return "缺 " + "、".join(texts) if texts else ""


def _code(item: dict[str, Any]) -> str:
    return item["code"] + (f"（{item['title']}）" if item.get("title") else "")
