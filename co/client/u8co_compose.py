"""复合写入 transactions（/v1/transactions）：在一个 U8 事务里按序执行多步写入，全部成功才提交。

混入 U8CoClient（经 u8co_doc_ops）。compose_ref(step, path) 构造 {"$ref": "step.path"} 引用前步结果。
"""

from __future__ import annotations

import re
from collections.abc import Sequence
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

COMPOSE_ROUTE = "/v1/transactions"
COMPOSE_MAX_STEPS = 20
_AS = re.compile(r"^[a-z][a-z0-9_]{0,31}\Z")
_STEP_PATH = re.compile(r"^[a-z0-9][a-z0-9/_-]{0,99}\Z")
STEP_FORBIDDEN_KEYS = frozenset(
    {
        "acc",
        "year",
        "operator",
        "date",
        "password",
        "password_enc",
        "dry_run",
        "idempotency_key",
        "caller",
        "caller_trust",
    }
)


@dataclass(frozen=True)
class ComposeStep:
    """复合写入的一个步骤：path 为不含 /v1/ 前缀的写路由名，body 不含信封字段，as_name 可选。"""

    path: str
    body: dict[str, Any]
    as_name: str | None = None


def compose_ref(step: str, path: str) -> dict[str, str]:
    """构造步骤间结果引用 {"$ref": "<step>.<path>"}。"""
    if not isinstance(step, str) or _AS.fullmatch(step) is None:
        raise ValueError("引用步骤名必须是小写字母开头的 1 到 32 位小写字母、数字或下划线")
    if not isinstance(path, str) or not path or path != path.strip() or path.startswith(".") or path.endswith("."):
        raise ValueError("引用路径必须是非空字段路径，如 id 或 head.cCode")
    return {"$ref": f"{step}.{path}"}


class U8CoComposeMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def transactions(
        self,
        call: U8Call,
        steps: Sequence[ComposeStep | dict[str, Any]],
        idempotency_key: str | None = None,
    ) -> dict[str, Any]:
        """在一个 U8 事务里按序执行多步写入。认证、预演（client.dry()）与幂等键（idempotency_key / client.keyed()）同其他写调用。"""
        body = _common(call)
        body["steps"] = _steps_payload(steps)
        return self.call(COMPOSE_ROUTE, with_key(body, idempotency_key))


def _steps_payload(steps: object) -> list[dict[str, Any]]:
    if not isinstance(steps, (list, tuple)) or not 0 < len(steps) <= COMPOSE_MAX_STEPS:
        raise ValueError(f"steps 必须是 1 到 {COMPOSE_MAX_STEPS} 步")
    seen_as: set[str] = set()
    items: list[dict[str, Any]] = []
    for index, raw in enumerate(steps):
        items.append(_one_step(index, raw, seen_as))
    return items


def _one_step(index: int, raw: object, seen_as: set[str]) -> dict[str, Any]:
    path, step_body, alias = _unpack(index, raw)
    if not isinstance(path, str) or _STEP_PATH.fullmatch(path) is None or path == "transactions":
        raise ValueError(f"steps.{index}.path 必须是有效的写路由名，不能是 transactions")
    if not isinstance(step_body, dict):
        raise ValueError(f"steps.{index}.body 必须是字典")
    for key in step_body:
        if isinstance(key, str) and key.lower() in STEP_FORBIDDEN_KEYS:
            raise ValueError(f"steps.{index}.body 不能包含信封或预演字段 {key}")
    item: dict[str, Any] = {"path": path, "body": dict(step_body)}
    if alias is not None:
        if not isinstance(alias, str) or _AS.fullmatch(alias) is None:
            raise ValueError(f"steps.{index}.as 必须是小写字母开头的 1 到 32 位小写字母、数字或下划线")
        if alias in seen_as:
            raise ValueError(f"steps.{index}.as 重复：{alias}")
        seen_as.add(alias)
        item["as"] = alias
    return item


def _unpack(index: int, raw: object) -> tuple[object, object, object]:
    if isinstance(raw, ComposeStep):
        return raw.path, raw.body, raw.as_name
    if isinstance(raw, dict):
        extra = set(raw) - {"path", "body", "as"}
        if extra:
            raise ValueError(f"steps.{index} 含有未知字段：{', '.join(sorted(extra))}")
        return raw.get("path"), raw.get("body"), raw.get("as")
    raise ValueError(f"steps.{index} 必须是 ComposeStep 或字典")
