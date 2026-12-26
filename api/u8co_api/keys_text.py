"""u8co-api keys 不带 --json 时的文字输出。"""

from __future__ import annotations

from collections.abc import Callable

_STATES = {"active": "可用", "disabled": "已停用", "expired": "已到期"}
_RIGHTS = {
    "read": "读",
    "write": "写",
    "mgmt": "经营管理",
    "perm_evaluate": "权限查询",
    "stats": "调用统计",
    "account_ops": "账套维护",
    "on_behalf_header": "代人调用",
}
_DONE = {"disable": "已停用。", "enable": "已启用。", "delete": "已删除。"}
_ONCE = "密钥只显示这一次，请立即存入调用方的令牌文件："


def render(command: str, result: dict) -> str:
    special: dict[str, Callable[[dict], str]] = {"create": _issued, "rotate": _issued, "list": _table}
    if command in special:
        return special[command](result)
    return "\n".join([*([_DONE[command]] if command in _DONE else []), *_lines(result["key"])])


def _issued(result: dict) -> str:
    parts = [*_lines(result["key"]), "", _ONCE, result["token"]]
    old = result.get("old")
    if old:
        parts += ["", f"原密钥 {old['id']}：{_STATES[old['state']]}，到期 {old['expires_at'] or '不限'}"]
    return "\n".join(parts)


def _table(result: dict) -> str:
    if not result["keys"]:
        return "没有密钥。"
    return "\n".join(
        "  ".join((key["id"], key["name"], _STATES[key["state"]], _rights(key), _accounts(key), key["expires_at"] or "不限"))
        for key in result["keys"]
    )


def _lines(key: dict) -> list[str]:
    lines = [
        f"编号：{key['id']}",
        f"名称：{key['name']}",
        f"状态：{_STATES[key['state']]}",
        f"权限：{_rights(key)}",
        f"账套：{_accounts(key)}",
    ]
    operators = key["operators"] or {}
    for name, title in (("allow", "可用操作员"), ("deny", "禁用操作员")):
        if operators.get(name):
            lines.append(f"{title}：{'、'.join(operators[name])}")
    if key["allowed_ips"]:
        lines.append(f"来源地址：{'、'.join(key['allowed_ips'])}")
    return [*lines, f"到期：{key['expires_at'] or '不限'}", f"创建：{key['created_at']}"]


def _rights(key: dict) -> str:
    return "、".join(title for name, title in _RIGHTS.items() if key[name])


def _accounts(key: dict) -> str:
    return "全部" if key["accounts"] == "all" else "、".join(key["accounts"])
