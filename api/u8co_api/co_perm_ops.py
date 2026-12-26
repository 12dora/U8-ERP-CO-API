"""写入操作的权限自检（perm/check_operations）：只读例外 → 要检查的（账套、操作员、操作编号），以及桥结果的收窄。

操作编号见 write_operations。编号所需的 U8 功能权限只登记在桥（WritePermCatalog），这里不认识任何功能编码。
"""

from __future__ import annotations

from collections.abc import Iterable, Iterator
from dataclasses import dataclass, field

from u8co_api.caller_rules import CallerScope, OperatorRule
from u8co_api.readonly_exceptions import ReadOnlyException, ascii_fold

# 桥 PermCheckOps 的 MaxOperators、MaxChecks：一次最多的操作员数、（操作员 × 操作编号）数。后者限定一次响应不超过约 8 MB。
_MAX_OPERATORS = 200
_MAX_CHECKS = 8000


def opened_ids(rule: ReadOnlyException) -> tuple[str, ...]:
    """一条只读例外放行的操作编号。"""
    return rule.ids


@dataclass(frozen=True)
class Ask:
    """本次自检的范围：调用方可用的账套（已按请求收窄）；请求里的操作员、操作编号，没给是空。"""

    accounts: tuple[str, ...]
    operators: tuple[str, ...] = ()
    operations: tuple[str, ...] = ()


@dataclass
class Plan:
    """账套 → 操作员 → 要检查的操作编号；unscoped 是没有操作员可查的项。"""

    checks: dict[str, dict[str, set[str]]] = field(default_factory=dict)
    unscoped: list[dict] = field(default_factory=list)

    def add(self, acc: str, operator: str, ids: Iterable[str]) -> None:
        users = self.checks.setdefault(acc, {})
        # 操作员编码不分大小写：同一人只查一次，保留先出现的写法。
        known = next((code for code in users if ascii_fold(code) == ascii_fold(operator)), operator)
        users.setdefault(known, set()).update(ids)


def plan_of(ask: Ask, rules: tuple[ReadOnlyException, ...], trust: tuple[CallerScope, ...]) -> Plan:
    """给了操作编号又给了操作员：逐一检查，不看是否已开放。否则按只读例外展开，再按请求收窄。"""
    plan = Plan()
    if ask.operations and ask.operators:
        for acc in ask.accounts:
            for operator in ask.operators:
                plan.add(acc, operator, ask.operations)
        return plan
    opened: set[str] = set()
    for rule in rules:
        accounts = [acc for acc in rule.accounts if acc in ask.accounts]
        ids = [one for one in opened_ids(rule) if not ask.operations or one in ask.operations]
        if accounts and ids and _add_rule(plan, rule, (accounts, ids), ask, trust):
            opened.update(ids)
    left = [one for one in ask.operations if one not in opened]
    if left:
        plan.unscoped.append({"accounts": list(ask.accounts), "operations": left})
    return plan


def _add_rule(
    plan: Plan, rule: ReadOnlyException, scope: tuple[list[str], list[str]], ask: Ask, trust: tuple[CallerScope, ...]
) -> bool:
    """把一条例外加进检查范围；没有账套可用（调用系统的信任项不含这些账套）时返回 False。"""
    accounts, ids = scope
    if rule.callers:
        groups = [group for caller in rule.callers for group in _caller_groups(caller, accounts, ask, trust)]
    else:
        groups = [(None, accounts, _named(rule.operators, ask.operators))]
    groups = [group for group in groups if group[1]]
    for caller, accounts, operators in groups:
        if operators is None:
            plan.unscoped.append({"accounts": accounts, "caller": caller, "operations": ids})
            continue
        for acc in accounts:
            for operator in operators:
                plan.add(acc, operator, ids)
    return bool(groups)


def _caller_groups(
    caller: str, accounts: list[str], ask: Ask, trust: tuple[CallerScope, ...]
) -> list[tuple[str, list[str], list[str] | None]]:
    """调用系统自己可用的账套（例外、请求和信任项 accounts 的交集）和操作员。同名的调用方密钥可以有多把，逐把计算。"""
    out: list[tuple[str, list[str], list[str] | None]] = []
    for entry in [one for one in trust if one.name == caller] or [None]:
        limit = None if entry is None else entry.accounts
        own = [acc for acc in accounts if limit is None or acc in limit]
        group = (caller, own, _allowed(None if entry is None else entry.operators, ask.operators))
        if group not in out:
            out.append(group)
    return out


def _named(configured: tuple[str, ...], asked: tuple[str, ...]) -> list[str]:
    wanted = {ascii_fold(code) for code in asked}
    return [code for code in configured if not wanted or ascii_fold(code) in wanted]


def _allowed(rule: OperatorRule | None, asked: tuple[str, ...]) -> list[str] | None:
    """调用系统可用的操作员：请求给的（去掉信任项不许用的），没给时取信任项的 allow 减 deny；没有可查的为 None。"""
    rule = rule or OperatorRule()
    if asked:
        return [code for code in asked if rule.permits(code)]
    return sorted(rule.allow - rule.deny) or None


def batches(users: dict[str, set[str]]) -> Iterator[dict]:
    """一个账套的检查范围按桥的上限分批：每批是一部分操作员和全部操作编号。"""
    operators, operations = list(users), sorted(set().union(*users.values()))
    size = max(1, min(_MAX_OPERATORS, _MAX_CHECKS // max(1, len(operations))))
    for start in range(0, len(operators), size):
        yield {"operators": operators[start : start + size], "operations": operations}


def account_result(acc: str, replies: list[dict], users: dict[str, set[str]]) -> dict:
    """合并各批结果。桥按（全部操作员 × 全部操作）回结果，每个操作员只留自己要检查的操作；没有登记依据的操作每批相同，取其中一批的。"""
    accounts = [account for reply in replies for account in reply["accounts"]]
    rows = [row for account in accounts for row in account["operators"]]
    out = {
        "acc": acc,
        "operators": [
            {**row, "operations": [one for one in row["operations"] if one["id"] in users[row["operator"]]]}
            for row in rows
        ],
    }
    undeclared = next((account["undeclared"] for account in accounts if account.get("undeclared")), None)
    return {**out, "undeclared": undeclared} if undeclared else out
