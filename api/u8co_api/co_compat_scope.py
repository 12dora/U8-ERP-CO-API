"""兼容性自检回复按调用方的账套授权收窄：桥是服务器范围的，账套库的信息只给有权使用该账套的调用方。

服务器范围的各段（sections、checked_at、baseline、recorded）任何有读权限的调用方都能看；
账套库（databases）、账套库范围的差异（scope 为 db:<库名>）和 inventory 里的账套库清单，只保留 acc 在调用方授权账套里的库。
UFSystem（服务器范围的系统库，键按不分大小写认）只给至少被授权一个账套的调用方，桥附在它上面的 acc、year（最近一次探测它的登录）一律清成 null；
其余每个库都必须有明确的 acc 且在授权账套里，缺 acc 的一律不给。
summary 只按调用方看得到的内容计算：桥的 drift 全部来自看不到的账套库时，按其余结果给出。
"""

from __future__ import annotations

from typing import Any

from u8co_api.auth import Caller

DB_PREFIX = "db:"
SYSTEM_DB = "ufsystem"


def granted_accounts(settings, caller: Caller) -> frozenset[str]:
    """调用方可用的账套：U8CO_ACCOUNTS ∩ 令牌的账套声明（与 co_service.allow_acc 判定的同一个集合）。"""
    allowed = frozenset(settings.accounts)
    if caller.accounts is None:
        return allowed
    return allowed & caller.accounts


def _is_system(key: str) -> bool:
    return key.lower() == SYSTEM_DB


def _visible_keys(databases: object, accounts: frozenset[str]) -> frozenset[str]:
    """可见的普通库的键：acc 必须明确给出并在授权账套里。UFSystem 不在此列（见 _scope_visible、_database_rows）。"""
    keys: set[str] = set()
    for item in databases if isinstance(databases, list) else ():
        if not isinstance(item, dict) or not isinstance(item.get("key"), str) or _is_system(item["key"]):
            continue
        acc = item.get("acc")
        if acc is not None and str(acc) in accounts:
            keys.add(item["key"])
    return frozenset(keys)


def _database_rows(rows: list, keys: frozenset[str], accounts: frozenset[str]) -> list[dict]:
    out = []
    for item in rows:
        key = item.get("key") if isinstance(item, dict) else None
        if not isinstance(key, str):
            continue
        if _is_system(key):
            if accounts:
                out.append(dict(item, acc=None, year=None))
        elif key in keys:
            out.append(item)
    return out


def _scope_visible(scope: object, keys: frozenset[str], accounts: frozenset[str]) -> bool:
    if not isinstance(scope, str) or not scope.startswith(DB_PREFIX):
        return True
    name = scope[len(DB_PREFIX) :]
    return bool(accounts) if _is_system(name) else name in keys


def _rows(reply: dict[str, Any], key: str) -> list[dict]:
    value = reply.get(key)
    return [item for item in value if isinstance(item, dict)] if isinstance(value, list) else []


def _differs(row: dict) -> bool:
    return row.get("status") == "drift"


def _summary_of(reply: dict[str, Any], seen: dict[str, Any]) -> Any:
    """桥的 summary 是 drift 而差异只在看不到的账套库时，按桥的次序取下一个：unknown、no_baseline、ok。"""
    summary = reply.get("summary")
    hidden = sum(map(_differs, _rows(reply, "databases"))) > sum(map(_differs, _rows(seen, "databases")))
    shown = seen.get("changes") or any(map(_differs, _rows(seen, "sections") + _rows(seen, "databases")))
    if summary != "drift" or not hidden or shown:
        return summary
    # 账套库探测失败不算 unknown；范围上的原因另含自检文件读写不了（基线不能比较时不会有账套库差异）。
    if any(item.get("status") == "unknown" or item.get("error") for item in _rows(reply, "sections")):
        return "unknown"
    return "no_baseline" if reply.get("baseline") is None else "ok"


def narrow(reply: dict[str, Any], accounts: frozenset[str]) -> dict[str, Any]:
    """只保留 accounts 里账套的库信息，summary 按留下的内容给。changes_truncated 保持桥的值（桥最多给 200 条差异）。"""
    keys = _visible_keys(reply.get("databases"), accounts)
    out = dict(reply)
    if "databases" in reply:
        rows = reply["databases"] if isinstance(reply["databases"], list) else []
        out["databases"] = _database_rows(rows, keys, accounts)
    if "changes" in reply:
        rows = reply["changes"] if isinstance(reply["changes"], list) else []
        out["changes"] = [
            item for item in rows if isinstance(item, dict) and _scope_visible(item.get("scope"), keys, accounts)
        ]
    inventory = reply.get("inventory")
    if isinstance(inventory, dict):
        out["inventory"] = {scope: item for scope, item in inventory.items() if _scope_visible(scope, keys, accounts)}
    if "summary" in reply:
        out["summary"] = _summary_of(reply, out)
    return out
