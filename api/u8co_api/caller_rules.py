"""一个调用方的限制项：名称、开关、账套上限和可用的 U8 操作员。信任配置（trust）和调用方密钥（caller_keys_file）共用。

解析失败抛 RuleError；where 是错误消息开头的位置说明，如「信任配置 app-a」。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Protocol

_NAME = re.compile(r"[A-Za-z][A-Za-z0-9_-]{0,62}\Z")
_ACCOUNT = re.compile(r"[0-9]{3}\Z")
_OPERATOR_KEYS = ("allow", "deny")


class RuleError(ValueError):
    """限制项的写法不对。field 是出问题的 JSON 键。"""

    def __init__(self, message: str, field: str = "") -> None:
        super().__init__(message)
        self.field = field


def operator_key(code: str) -> str:
    return code.strip().casefold()


@dataclass(frozen=True)
class OperatorRule:
    """调用方可用的 U8 登录操作员：allow 非空时只能用其中的，deny 里的一律不能用（deny 优先）。已规范化（去空白、casefold）。"""

    allow: frozenset[str] = frozenset()
    deny: frozenset[str] = frozenset()

    def permits(self, operator: object) -> bool:
        if not isinstance(operator, str):
            return False
        key = operator_key(operator)
        if key in self.deny:
            return False
        return not self.allow or key in self.allow


class CallerScope(Protocol):
    """按名称找调用方的账套上限和操作员范围时用到的字段（TrustEntry、KeyEntry 都有）。"""

    @property
    def name(self) -> str: ...

    @property
    def accounts(self) -> tuple[str, ...] | None: ...

    @property
    def operators(self) -> OperatorRule | None: ...


def is_name(text: str) -> bool:
    return _NAME.fullmatch(text) is not None


def parse_flag(item: dict, key: str, where: str) -> bool:
    value = item.get(key, False)
    if not isinstance(value, bool):
        raise RuleError(f"{where} 的 {key} 必须是 true 或 false", key)
    return value


def parse_accounts(raw: object, where: str) -> tuple[str, ...] | None:
    # 不写为不限；写了就必须是非空、不重复的三位数字账套号列表。
    if raw is None:
        return None
    if not isinstance(raw, list) or not raw:
        raise RuleError(f"{where} 的 accounts 必须是非空的账套号数组", "accounts")
    for item in raw:
        if not isinstance(item, str) or _ACCOUNT.fullmatch(item) is None:
            raise RuleError(f"{where} 的 accounts 里的账套号必须是三位数字的字符串: {item!r}", "accounts")
    if len(set(raw)) != len(raw):
        raise RuleError(f"{where} 的 accounts 有重复的账套号", "accounts")
    return tuple(raw)


def parse_operators(raw: object, where: str) -> OperatorRule | None:
    # 不写、或 allow / deny 都为空为不限；写了就必须是对象，只收 allow、deny，各是非空字符串数组。
    if raw is None:
        return None
    if not isinstance(raw, dict):
        raise RuleError(f"{where} 的 operators 必须是对象", "operators")
    unknown = sorted(str(key) for key in set(raw) - set(_OPERATOR_KEYS))
    if unknown:
        raise RuleError(f"{where} 的 operators 有未知字段: {', '.join(unknown)}", "operators")
    allow = _operator_list(raw.get("allow"), where, "allow")
    deny = _operator_list(raw.get("deny"), where, "deny")
    if not allow and not deny:
        return None
    return OperatorRule(allow, deny)


def _operator_list(raw: object, where: str, key: str) -> frozenset[str]:
    if raw is None:
        return frozenset()
    if not isinstance(raw, list):
        raise RuleError(f"{where} 的 operators.{key} 必须是操作员编码数组", "operators")
    for item in raw:
        if not isinstance(item, str) or not item.strip():
            raise RuleError(f"{where} 的 operators.{key} 里的操作员编码必须是非空字符串: {item!r}", "operators")
    return frozenset(operator_key(item) for item in raw)
