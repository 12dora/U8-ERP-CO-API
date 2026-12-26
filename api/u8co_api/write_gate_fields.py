"""写入闸门（分类器、连带写入、只读例外）在解析期读取的字段，以及只认字面 true 的放宽开关的清单。

复合写入（co_compose）据此在解析期拒绝这些字段上的 $ref，避免闸门看到占位对象而跳过判定。
与桥 ComposeRef.cs（ForbiddenTop 与嵌套路径检查）保持同一份集合（test_co_compose 逐项比对）。
"""

from __future__ import annotations

from typing import Any

from u8co_api.co_gen_sale_out import ALLOW_OVER
from u8co_api.write_class import CLASSIFY_FIELDS
from u8co_api.write_implied import IMPLIED, WITH_ARAP_UNVERIFY
from u8co_api.write_operation_ids import PRE_AUDIT

# 连带写入触发键里的容器字段（dispatch 自身不能是 $ref，但内部字段允许 $ref）。
_IMPLIED_CONTAINERS = frozenset(("dispatch",))
_IMPLIED_SCALAR_KEYS = frozenset(key for key, *_ in IMPLIED if key not in _IMPLIED_CONTAINERS)

# 顶层及其任意深度都禁止出现 $ref 的闸门字段。
FORBIDDEN_TOP: frozenset[str] = CLASSIFY_FIELDS | _IMPLIED_SCALAR_KEYS | frozenset((WITH_ARAP_UNVERIFY, PRE_AUDIT, ALLOW_OVER))

# 嵌套标量路径（其下任意深度禁止 $ref）：receipt.type、ids[].type。
FORBIDDEN_NESTED: frozenset[str] = frozenset(("receipt.type", "ids[].type"))

# 容器字段自身不能直接是 $ref（内部元素允许 $ref）：lines、dispatch。
FORBIDDEN_DIRECT: frozenset[str] = frozenset(("lines",)) | _IMPLIED_CONTAINERS

# 单一集合导出：与桥 ComposeRef.cs 核对用（顶层键、嵌套标量路径、直接禁 ref 的容器键）。
GATE_REF_FIELDS = (FORBIDDEN_TOP, FORBIDDEN_NESTED, FORBIDDEN_DIRECT)


def is_ref(value: object) -> bool:
    """判断一个 JSON 值是否为 $ref 对象。"""
    return isinstance(value, dict) and "$ref" in value


def contains_any_ref(value: object) -> bool:
    """递归判断任意深度是否包含 $ref 对象（同桥 ComposeRef.ContainsAnyRef）。"""
    if is_ref(value):
        return True
    if isinstance(value, dict):
        return any(contains_any_ref(child) for child in value.values())
    if isinstance(value, list):
        return any(contains_any_ref(item) for item in value)
    return False


def find_forbidden_ref(body: dict[str, Any]) -> str | None:
    """返回步骤 body 中违反闸门 $ref 禁令的字段路径；全部合规返回 None。"""
    for key, value in body.items():
        found = _check_field(key, value)
        if found is not None:
            return found
    return None


def _check_field(key: str, value: Any) -> str | None:
    low = key.lower()
    if low in FORBIDDEN_TOP and contains_any_ref(value):
        return key
    if low in FORBIDDEN_DIRECT and is_ref(value):
        return key
    for pattern in FORBIDDEN_NESTED:
        found = _check_nested_entry(pattern, key, value)
        if found is not None:
            return found
    return None


def _check_nested_entry(pattern: str, key: str, value: Any) -> str | None:
    """按 FORBIDDEN_NESTED 声明的路径模式（parent.child 或 parent[].child）通用校验嵌套 $ref。"""
    parent, sep, child = pattern.partition(".")
    if not sep or not parent or not child:
        return None
    is_list = parent.endswith("[]")
    parent_key = parent[:-2] if is_list else parent
    if key.lower() != parent_key.lower():
        return None
    if is_list:
        return _check_list_child(key, value, child.lower())
    return _check_dict_child(key, value, child.lower())


def _check_dict_child(prefix: str, value: Any, child_low: str) -> str | None:
    if not isinstance(value, dict):
        return None
    for sub_key, sub_val in value.items():
        if sub_key.lower() == child_low and contains_any_ref(sub_val):
            return f"{prefix}.{sub_key}"
    return None


def _check_list_child(key: str, value: Any, child_low: str) -> str | None:
    if not isinstance(value, list):
        return None
    for idx, item in enumerate(value):
        found = _check_dict_child(f"{key}.{idx}", item, child_low)
        if found is not None:
            return found
    return None
